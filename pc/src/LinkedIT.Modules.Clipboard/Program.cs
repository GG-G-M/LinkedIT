using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LinkedIT.Core;
using LinkedIT.Transport;

namespace LinkedIT.Modules.Clipboard;

/// <summary>
/// The clipboard module. Speaks line-delimited JSON on stdin/stdout while the
/// host runs it as a separate process (<c>serve</c>). Text is moved through a
/// small dex helper executed on the phone with <c>app_process</c> as the adb
/// shell user, so it needs no APK and leaves Gboard as the keyboard.
/// </summary>
internal static class Program
{
    private const string RemoteDex = "/data/local/tmp/linkedit-clipboard.dex";
    private const string RemoteText = "/data/local/tmp/linkedit-clipboard.txt";
    private const string HelperClass = "ClipboardBridge";
    private const string BridgePublicPath = "/sdcard/Download/LinkedIT/clipboard-bridge.b64";
    private const string BridgeAppPath =
        "/sdcard/Android/data/io.github.gggm.linkedit/files/clipboard-bridge.b64";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static readonly Lazy<string> DexPath = new(ExtractDex);

    private static async Task<int> Main(string[] args)
    {
        if (args.Length > 0 && !string.Equals(args[0], "serve", StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine($"unknown argument: {args[0]} (expected 'serve')");
            return 2;
        }

        using var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false))
        {
            AutoFlush = true
        };

        string? line;
        while ((line = await input.ReadLineAsync()) is not null)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var response = await HandleAsync(line);
            await output.WriteLineAsync(response.ToJsonString(JsonOptions));
        }

        return 0;
    }

    private static async Task<JsonObject> HandleAsync(string line)
    {
        string? id = null;

        try
        {
            var node = JsonNode.Parse(line)?.AsObject()
                       ?? throw new InvalidOperationException("request must be a JSON object");

            id = node["id"]?.GetValue<string>();
            var method = node["method"]?.GetValue<string>()
                         ?? throw new InvalidOperationException("method is required");
            var parameters = node["params"] as JsonObject ?? new JsonObject();

            var result = method switch
            {
                "ping" => new JsonObject
                {
                    ["module"] = "clipboard",
                    ["apiVersion"] = ModuleLoader.HostApiVersion,
                    ["protocolVersion"] = ProtocolInfo.Version
                },
                "clipboard.set" => await SetAsync(parameters),
                "clipboard.get" => await GetAsync(parameters),
                "clipboard.bridge.read" => await ReadBridgeAsync(parameters),
                _ => throw new InvalidOperationException($"unknown method: {method}")
            };

            return new JsonObject { ["id"] = id, ["result"] = result };
        }
        catch (Exception ex)
        {
            return new JsonObject { ["id"] = id, ["error"] = ex.Message };
        }
    }

    private static async Task<JsonObject> SetAsync(JsonObject parameters)
    {
        var serial = RequiredString(parameters, "serial");
        var text = parameters["text"]?.GetValue<string>()
                   ?? throw new InvalidOperationException("text is required");

        var adb = new AdbClient();
        await adb.PushAsync(serial, DexPath.Value, RemoteDex);

        var localText = Path.Combine(
            Path.GetTempPath(),
            "LinkedIT",
            $"clipboard-{Guid.NewGuid():N}.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(localText)!);

        try
        {
            await File.WriteAllTextAsync(localText, text, new UTF8Encoding(false));
            await adb.PushAsync(serial, localText, RemoteText);
        }
        finally
        {
            try { File.Delete(localText); } catch (IOException) { }
        }

        var output = await adb.ShellAsync(
            serial,
            $"CLASSPATH={RemoteDex} app_process /system/bin {HelperClass} set {RemoteText}");
        var status = LastStatusLine(output);

        if (!string.Equals(status, "OK", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                status.StartsWith("ERR", StringComparison.Ordinal)
                    ? status[4..].Trim()
                    : $"clipboard helper failed: {status}");
        }

        return new JsonObject { ["ok"] = true };
    }

    private static async Task<JsonObject> GetAsync(JsonObject parameters)
    {
        var serial = RequiredString(parameters, "serial");
        var adb = new AdbClient();
        await adb.PushAsync(serial, DexPath.Value, RemoteDex);

        var output = await adb.ShellAsync(
            serial,
            $"CLASSPATH={RemoteDex} app_process /system/bin {HelperClass} get");
        var status = LastStatusLine(output);

        if (string.Equals(status, "DENIED", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "Android 17 blocks background clipboard reads. Sending PC text to the phone works; " +
                "reading the phone clipboard needs the LinkedIT phone app open in the foreground.");
        }

        if (status.StartsWith("ERR", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(status[4..].Trim());
        }

        if (!status.StartsWith("OK", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"clipboard helper failed: {status}");
        }

        var encoded = status.Length > 2 ? status[3..].Trim() : string.Empty;
        var text = encoded.Length == 0
            ? string.Empty
            : Encoding.UTF8.GetString(Convert.FromBase64String(encoded));

        return new JsonObject
        {
            ["ok"] = true,
            ["text"] = text
        };
    }

    /// <summary>
    /// Reads the foreground LinkedIT phone app's clipboard bridge file. The
    /// phone writes base64 so whitespace survives adb shell output trimming.
    /// Returns empty text when the app has not written a clip yet.
    /// </summary>
    private static async Task<JsonObject> ReadBridgeAsync(JsonObject parameters)
    {
        var serial = RequiredString(parameters, "serial");
        var adb = new AdbClient();
        var command =
            $"if [ -f {BridgePublicPath} ]; then cat {BridgePublicPath}; " +
            $"elif [ -f {BridgeAppPath} ]; then cat {BridgeAppPath}; fi";

        var raw = (await adb.ShellAsync(serial, command)).Trim();
        if (raw.Length == 0)
        {
            return new JsonObject
            {
                ["ok"] = true,
                ["text"] = string.Empty,
                ["stamp"] = string.Empty
            };
        }

        // The phone writes "<epochMillis>:<base64>"; older/plain files may hold just base64.
        var separator = raw.IndexOf(':');
        var stamp = string.Empty;
        var encoded = raw;
        if (separator > 0 && long.TryParse(raw[..separator], out _))
        {
            stamp = raw[..separator];
            encoded = raw[(separator + 1)..];
        }

        string text;
        try
        {
            text = Encoding.UTF8.GetString(Convert.FromBase64String(encoded));
        }
        catch (FormatException)
        {
            throw new InvalidOperationException("clipboard bridge file is not valid base64");
        }

        return new JsonObject
        {
            ["ok"] = true,
            ["text"] = text,
            ["stamp"] = stamp
        };
    }

    private static string LastStatusLine(string output)
    {
        var lines = output.Split(
            ['\r', '\n'],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        return lines.Length == 0 ? string.Empty : lines[^1];
    }

    private static string ExtractDex()
    {
        var directory = Path.Combine(Path.GetTempPath(), "LinkedIT");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "clipboard-bridge.dex");

        using var resource = Assembly.GetExecutingAssembly()
            .GetManifestResourceStream("clipboard-bridge.dex")
            ?? throw new InvalidOperationException("embedded clipboard helper is missing");
        using var file = File.Create(path);
        resource.CopyTo(file);

        return path;
    }

    private static string RequiredString(JsonObject parameters, string name)
    {
        var value = parameters[name]?.GetValue<string>();

        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidOperationException($"{name} is required");
        }

        return value;
    }
}
