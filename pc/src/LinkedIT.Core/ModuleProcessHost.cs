using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LinkedIT.Core;

/// <summary>
/// Runs one module as a separate process and talks to it with line-delimited
/// JSON over stdin/stdout:
/// <code>{"id":"…","method":"files.push","params":{…}}</code> →
/// <code>{"id":"…","result":{…}}</code> or <code>{"id":"…","error":"…"}</code>.
/// Lines without an <c>id</c> are events and are ignored for now.
/// </summary>
public sealed class ModuleProcessHost : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly string _entryPath;
    private readonly string _workingDirectory;
    private readonly string[] _arguments;
    private readonly Dictionary<string, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly object _gate = new();
    private readonly StringBuilder _stderrTail = new();
    private Process? _process;
    private StreamWriter? _input;
    private bool _disposed;

    public ModuleProcessHost(string entryPath, string workingDirectory, params string[] arguments)
    {
        _entryPath = entryPath;
        _workingDirectory = workingDirectory;
        _arguments = arguments;
    }

    public bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                return _process is { HasExited: false };
            }
        }
    }

    /// <summary>Sends one request and waits for the matching response.</summary>
    public async Task<JsonElement> SendAsync(
        string method,
        object? parameters = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var id = Guid.NewGuid().ToString("N");
        var completion = new TaskCompletionSource<JsonElement>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        var request = new JsonObject
        {
            ["id"] = id,
            ["method"] = method,
            ["params"] = parameters is null
                ? new JsonObject()
                : JsonSerializer.SerializeToNode(parameters, JsonOptions) ?? new JsonObject()
        };

        try
        {
            lock (_gate)
            {
                StartIfNeeded();
                _pending[id] = completion;
                _input!.WriteLine(request.ToJsonString(JsonOptions));
                _input.Flush();
            }
        }
        catch (Exception ex)
        {
            RemovePending(id);
            throw new InvalidOperationException(
                $"could not send '{method}' to module '{Path.GetFileName(_entryPath)}': {ex.Message}",
                ex);
        }

        var effectiveTimeout = timeout ?? TimeSpan.FromSeconds(60);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(effectiveTimeout);

        try
        {
            return await completion.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            RemovePending(id);
            throw new TimeoutException(
                $"module '{Path.GetFileName(_entryPath)}' did not answer '{method}' " +
                $"within {effectiveTimeout.TotalSeconds:0} s");
        }
        catch (OperationCanceledException)
        {
            RemovePending(id);
            throw;
        }
    }

    private void StartIfNeeded()
    {
        if (_process is { HasExited: false })
        {
            return;
        }

        var entry = Path.IsPathRooted(_entryPath)
            ? _entryPath
            : Path.Combine(_workingDirectory, _entryPath);

        if (!File.Exists(entry))
        {
            throw new FileNotFoundException($"module entry not found: {entry}", entry);
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = entry,
            WorkingDirectory = _workingDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        foreach (var argument in _arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        process.Start();

        _process = process;
        _input = process.StandardInput;

        _ = Task.Run(() => ReadOutputAsync(process));
        _ = Task.Run(() => ReadErrorAsync(process));
        _ = Task.Run(() => WatchExitAsync(process));
    }

    private async Task ReadOutputAsync(Process process)
    {
        try
        {
            while (await process.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                Dispatch(line);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // The process is shutting down; WatchExitAsync reports the exit.
        }
    }

    private async Task ReadErrorAsync(Process process)
    {
        try
        {
            while (await process.StandardError.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                lock (_gate)
                {
                    _stderrTail.AppendLine(line);
                    if (_stderrTail.Length > 4000)
                    {
                        _stderrTail.Remove(0, _stderrTail.Length - 4000);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // Process shut down; nothing useful left to record.
        }
    }

    private async Task WatchExitAsync(Process process)
    {
        try
        {
            await process.WaitForExitAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            return;
        }

        int exitCode;
        try
        {
            exitCode = process.ExitCode;
        }
        catch (InvalidOperationException)
        {
            return;
        }

        string stderr;
        lock (_gate)
        {
            stderr = _stderrTail.ToString().Trim();
            if (ReferenceEquals(_process, process))
            {
                _process = null;
                _input = null;
            }
        }

        var message = $"module '{Path.GetFileName(_entryPath)}' exited with code {exitCode}" +
                      (stderr.Length > 0 ? $": {stderr}" : string.Empty);

        FailAll(message);
    }

    private void Dispatch(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return;
        }

        try
        {
            var node = JsonNode.Parse(line)?.AsObject();
            if (node is null)
            {
                return;
            }

            var id = node["id"]?.GetValue<string>();
            if (id is null)
            {
                return; // event line; ignored for now
            }

            TaskCompletionSource<JsonElement>? completion;
            lock (_gate)
            {
                if (!_pending.Remove(id, out completion))
                {
                    return;
                }
            }

            if (node["error"] is { } error)
            {
                var message = error is JsonValue value && value.TryGetValue<string>(out var text)
                    ? text
                    : error.ToJsonString();
                completion.TrySetException(new InvalidOperationException(message));
                return;
            }

            var result = node["result"] is { } resultNode
                ? JsonSerializer.SerializeToElement(resultNode)
                : JsonSerializer.SerializeToElement(new JsonObject());

            completion.TrySetResult(result);
        }
        catch (JsonException)
        {
            // Not JSON: the module wrote diagnostic text to stdout; ignore it.
        }
        catch (InvalidOperationException)
        {
            // Malformed envelope; the request will time out instead of crashing the host.
        }
    }

    private void RemovePending(string id)
    {
        lock (_gate)
        {
            _pending.Remove(id);
        }
    }

    private void FailAll(string message)
    {
        List<TaskCompletionSource<JsonElement>> completions;
        lock (_gate)
        {
            completions = _pending.Values.ToList();
            _pending.Clear();
        }

        foreach (var completion in completions)
        {
            completion.TrySetException(new InvalidOperationException(message));
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        Process? process;
        lock (_gate)
        {
            process = _process;
            _process = null;
            _input = null;
        }

        if (process is not null)
        {
            try
            {
                if (!process.HasExited)
                {
                    try
                    {
                        process.StandardInput.Close();
                    }
                    catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
                    {
                        // The pipe may already be gone.
                    }

                    if (!process.WaitForExit(1500))
                    {
                        process.Kill(entireProcessTree: true);
                        process.WaitForExit(1500);
                    }
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // Process already gone.
            }
            finally
            {
                process.Dispose();
            }
        }

        FailAll("module host disposed");
    }
}
