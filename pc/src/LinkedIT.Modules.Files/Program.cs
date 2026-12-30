using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LinkedIT.Core;
using LinkedIT.Transport;

namespace LinkedIT.Modules.Files;

/// <summary>
/// The files module. Speaks line-delimited JSON on stdin/stdout while the host
/// runs it as a separate process (<c>serve</c>), so a crash in adb handling
/// never takes the app down with it.
/// </summary>
internal static class Program
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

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
                    ["module"] = "files",
                    ["apiVersion"] = ModuleLoader.HostApiVersion,
                    ["protocolVersion"] = ProtocolInfo.Version
                },
                "files.push" => await PushAsync(parameters),
                "files.pull" => await PullAsync(parameters),
                "files.list" => await ListAsync(parameters),
                _ => throw new InvalidOperationException($"unknown method: {method}")
            };

            return new JsonObject { ["id"] = id, ["result"] = result };
        }
        catch (Exception ex)
        {
            return new JsonObject { ["id"] = id, ["error"] = ex.Message };
        }
    }

    private static async Task<JsonObject> PushAsync(JsonObject parameters)
    {
        var serial = RequiredString(parameters, "serial");
        var localPath = RequiredString(parameters, "localPath");
        var remotePath = RequiredString(parameters, "remotePath");

        if (!File.Exists(localPath) && !Directory.Exists(localPath))
        {
            throw new InvalidOperationException($"local file not found: {localPath}");
        }

        await new AdbClient().PushAsync(serial, localPath, remotePath);

        return new JsonObject
        {
            ["ok"] = true,
            ["remotePath"] = remotePath
        };
    }

    private static async Task<JsonObject> PullAsync(JsonObject parameters)
    {
        var serial = RequiredString(parameters, "serial");
        var remotePath = RequiredString(parameters, "remotePath");
        var localPath = RequiredString(parameters, "localPath");

        var directory = Path.GetDirectoryName(localPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await new AdbClient().PullAsync(serial, remotePath, localPath);

        return new JsonObject
        {
            ["ok"] = true,
            ["localPath"] = localPath
        };
    }

    private static async Task<JsonObject> ListAsync(JsonObject parameters)
    {
        var serial = RequiredString(parameters, "serial");
        var path = RequiredString(parameters, "path");

        if (!path.StartsWith('/'))
        {
            throw new InvalidOperationException("path must be absolute, e.g. /sdcard/Download");
        }

        if (path.Contains('\'') || path.Contains('\n') || path.Contains('\r'))
        {
            throw new InvalidOperationException("path contains unsupported characters");
        }

        var output = await new AdbClient().ShellAsync(serial, $"ls -1p '{path}'");
        var entries = new JsonArray();

        foreach (var raw in output.Split(
                     ['\r', '\n'],
                     StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var isDirectory = raw.EndsWith('/');
            var name = isDirectory ? raw[..^1] : raw;

            if (name.Length == 0)
            {
                continue;
            }

            entries.Add(new JsonObject
            {
                ["name"] = name,
                ["isDirectory"] = isDirectory
            });
        }

        return new JsonObject
        {
            ["path"] = path,
            ["entries"] = entries
        };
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
