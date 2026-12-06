using LinkedIT.Core;

namespace LinkedIT.Transport;

/// <summary>
/// Thin wrapper over the adb executable. Phase 1 drives the phone through this
/// before any phone-side code exists.
/// </summary>
public sealed class AdbClient
{
    private readonly string _adbPath;

    public AdbClient(string? adbPath = null)
    {
        _adbPath = adbPath ?? AdbLocator.Find();
    }

    public string AdbPath => _adbPath;

    public async Task<IReadOnlyList<DeviceInfo>> GetDevicesAsync(
        CancellationToken cancellationToken = default)
    {
        var result = await ProcessRunner
            .RunAsync(_adbPath, ["devices", "-l"], cancellationToken)
            .ConfigureAwait(false);

        return ParseDevices(result.StdOut);
    }

    public async Task PushAsync(
        string serial,
        string localPath,
        string remotePath,
        CancellationToken cancellationToken = default)
    {
        var result = await ProcessRunner
            .RunAsync(_adbPath, ["-s", serial, "push", localPath, remotePath], cancellationToken)
            .ConfigureAwait(false);

        EnsureSuccess(result, "adb push");
    }

    public async Task PullAsync(
        string serial,
        string remotePath,
        string localPath,
        CancellationToken cancellationToken = default)
    {
        var result = await ProcessRunner
            .RunAsync(_adbPath, ["-s", serial, "pull", remotePath, localPath], cancellationToken)
            .ConfigureAwait(false);

        EnsureSuccess(result, "adb pull");
    }

    public async Task<string> ShellAsync(
        string serial,
        string command,
        CancellationToken cancellationToken = default)
    {
        var result = await ProcessRunner
            .RunAsync(_adbPath, ["-s", serial, "shell", command], cancellationToken)
            .ConfigureAwait(false);

        EnsureSuccess(result, "adb shell");
        return result.StdOut.Trim();
    }

    /// <summary>
    /// Parses <c>adb devices -l</c>. Kept public and pure so it can be tested
    /// without a phone attached.
    /// </summary>
    public static IReadOnlyList<DeviceInfo> ParseDevices(string output)
    {
        var devices = new List<DeviceInfo>();

        foreach (var rawLine in output.Split('\n'))
        {
            var line = rawLine.Trim();

            if (line.Length == 0 ||
                line.StartsWith("List of devices", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith('*'))
            {
                continue;
            }

            var parts = line.Split(
                [' ', '\t'],
                StringSplitOptions.RemoveEmptyEntries);

            if (parts.Length < 2)
            {
                continue;
            }

            var serial = parts[0];
            var state = parts[1];

            string? model = null;
            string? product = null;
            string? transport = null;

            for (var i = 2; i < parts.Length; i++)
            {
                var token = parts[i];

                if (token.StartsWith("model:", StringComparison.Ordinal))
                {
                    model = token[6..].Replace('_', ' ');
                }
                else if (token.StartsWith("product:", StringComparison.Ordinal))
                {
                    product = token[8..];
                }
                else if (token.StartsWith("transport_id:", StringComparison.Ordinal))
                {
                    transport = token[13..];
                }
            }

            devices.Add(new DeviceInfo(serial, state, model, product, transport));
        }

        return devices;
    }

    private static void EnsureSuccess(ProcessResult result, string operation)
    {
        if (result.ExitCode == 0)
        {
            return;
        }

        var message = string.IsNullOrWhiteSpace(result.StdErr)
            ? result.StdOut
            : result.StdErr;

        throw new InvalidOperationException(
            $"{operation} failed (exit {result.ExitCode}): {message.Trim()}");
    }
}
