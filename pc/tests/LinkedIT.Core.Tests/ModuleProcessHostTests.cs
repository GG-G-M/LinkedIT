using LinkedIT.Core;

namespace LinkedIT.Core.Tests;

public sealed class ModuleProcessHostTests
{
    private static string FilesDirectory => Path.Combine(
        AppContext.BaseDirectory, "modules", "files");

    private static ModuleProcessHost CreateHost() =>
        new("LinkedIT.Modules.Files.exe", FilesDirectory, "serve");

    [Fact]
    public async Task Starts_the_module_as_a_process_and_answers_ping()
    {
        Assert.True(File.Exists(Path.Combine(FilesDirectory, "LinkedIT.Modules.Files.exe")),
            "files module was not copied into the test output");

        using var host = CreateHost();

        var result = await host.SendAsync("ping", timeout: TimeSpan.FromSeconds(15));

        Assert.Equal("files", result.GetProperty("module").GetString());
        Assert.Equal(ModuleLoader.HostApiVersion, result.GetProperty("apiVersion").GetInt32());
        Assert.Equal(ProtocolInfo.Version, result.GetProperty("protocolVersion").GetInt32());
        Assert.True(host.IsRunning);
    }

    [Fact]
    public async Task Matches_concurrent_responses_by_id()
    {
        using var host = CreateHost();

        var results = await Task.WhenAll(
            Enumerable.Range(0, 6).Select(_ => host.SendAsync("ping")));

        Assert.All(results, result =>
            Assert.Equal("files", result.GetProperty("module").GetString()));
    }

    [Fact]
    public async Task Surfaces_a_module_error_without_killing_the_process()
    {
        using var host = CreateHost();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => host.SendAsync("no.such.method"));

        Assert.Contains("unknown method", error.Message);
        Assert.True(host.IsRunning);

        var stillAlive = await host.SendAsync("ping");
        Assert.Equal("files", stillAlive.GetProperty("module").GetString());
    }

    [Fact]
    public async Task Missing_entry_gives_a_clear_error()
    {
        using var host = new ModuleProcessHost("missing.exe", FilesDirectory);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => host.SendAsync("ping"));

        Assert.Contains("module entry not found", error.Message);
    }

    [Fact]
    public async Task Rejects_unsafe_list_paths_before_touching_adb()
    {
        using var host = CreateHost();

        var relative = await Assert.ThrowsAsync<InvalidOperationException>(
            () => host.SendAsync("files.list", new { serial = "x", path = "sdcard" }));
        Assert.Contains("absolute", relative.Message);

        var unsafePath = await Assert.ThrowsAsync<InvalidOperationException>(
            () => host.SendAsync("files.list", new { serial = "x", path = "/sdcard/'bad" }));
        Assert.Contains("unsupported characters", unsafePath.Message);
    }

    [Fact]
    public async Task Push_reports_a_missing_local_file()
    {
        using var host = CreateHost();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => host.SendAsync("files.push", new
            {
                serial = "x",
                localPath = Path.Combine(Path.GetTempPath(), "linked-it-missing-file.txt"),
                remotePath = "/sdcard/Download/"
            }));

        Assert.Contains("local file not found", error.Message);
    }

    [Fact]
    public void Repo_manifests_load_from_the_real_modules_folder()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "modules");
        var results = new ModuleLoader().Discover(root);

        Assert.Contains(results, r => r.IsValid && r.Manifest!.Id == "files");
        Assert.Contains(results, r => r.IsValid && r.Manifest!.Id == "clipboard");
        Assert.Contains(results, r => r.IsValid && r.Manifest!.Id == "example");

        var files = Assert.Single(results, r => r.Path.EndsWith("files", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("LinkedIT.Modules.Files.exe", files.Manifest!.Entry);

        var clipboard = Assert.Single(results, r => r.Path.EndsWith("clipboard", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("LinkedIT.Modules.Clipboard.exe", clipboard.Manifest!.Entry);
    }
}
