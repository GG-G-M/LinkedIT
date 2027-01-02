using LinkedIT.Core;
using LinkedIT.Transport;

namespace LinkedIT.Core.Tests;

public sealed class ModuleLoaderTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "linked-it-tests-" + Guid.NewGuid().ToString("N"));

    public ModuleLoaderTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
    }

    private string WriteModule(string folder, string json)
    {
        var dir = Path.Combine(_root, folder);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "manifest.json"), json);
        return dir;
    }

    [Fact]
    public void Discovers_valid_manifest_with_all_fields()
    {
        WriteModule("example", """
        {
          "id": "example",
          "name": "Example Module",
          "apiVersion": 1,
          "requires": ["storage"],
          "provides": ["rpc.example.ping"],
          "entry": "example.exe",
          "sha256": "abc"
        }
        """);

        var results = new ModuleLoader().Discover(_root);

        var result = Assert.Single(results);
        Assert.True(result.IsValid);
        Assert.Null(result.Error);
        var manifest = Assert.IsType<ModuleManifest>(result.Manifest);
        Assert.Equal("example", manifest.Id);
        Assert.Equal("Example Module", manifest.Name);
        Assert.Equal(1, manifest.ApiVersion);
        Assert.Equal(["storage"], manifest.Requires);
        Assert.Equal(["rpc.example.ping"], manifest.Provides);
        Assert.Equal("example.exe", manifest.Entry);
        Assert.Equal("abc", manifest.Sha256);
    }

    [Fact]
    public void Missing_manifest_is_an_error_not_a_crash()
    {
        Directory.CreateDirectory(Path.Combine(_root, "empty"));

        var result = Assert.Single(new ModuleLoader().Discover(_root));

        Assert.False(result.IsValid);
        Assert.Null(result.Manifest);
        Assert.Equal("manifest.json not found", result.Error);
    }

    [Fact]
    public void Invalid_json_is_reported()
    {
        WriteModule("broken", "{ not json");

        var result = Assert.Single(new ModuleLoader().Discover(_root));

        Assert.False(result.IsValid);
        Assert.StartsWith("invalid JSON", result.Error);
    }

    [Theory]
    [InlineData("""{"id":"x","name":"X","apiVersion":2,"entry":"x.exe"}""", "apiVersion 2")]
    [InlineData("""{"id":"","name":"X","apiVersion":1,"entry":"x.exe"}""", "id is required")]
    [InlineData("""{"id":"x","name":"","apiVersion":1,"entry":"x.exe"}""", "name is required")]
    [InlineData("""{"id":"x","name":"X","apiVersion":1,"entry":""}""", "entry is required")]
    public void Rejects_invalid_manifests_with_a_readable_error(string json, string expected)
    {
        WriteModule("bad", json);

        var result = Assert.Single(new ModuleLoader().Discover(_root));

        Assert.False(result.IsValid);
        Assert.Contains(expected, result.Error);
    }

    [Fact]
    public void One_bad_module_does_not_hide_a_valid_one()
    {
        WriteModule("good", """{"id":"good","name":"Good","apiVersion":1,"entry":"good.exe"}""");
        WriteModule("bad", """{"id":"bad","name":"Bad","apiVersion":99,"entry":"bad.exe"}""");

        var results = new ModuleLoader().Discover(_root);

        Assert.Equal(2, results.Count);
        Assert.Single(results, r => r.IsValid);
        Assert.Single(results, r => !r.IsValid);
    }

    [Fact]
    public void Missing_root_returns_empty()
    {
        Assert.Empty(new ModuleLoader().Discover(Path.Combine(_root, "nope")));
    }
}

public sealed class AdbClientParserTests
{
    [Fact]
    public void Parses_a_connected_device_with_all_tokens()
    {
        const string output = """
        List of devices attached
        a1b2c3d4       device product:zircon model:2405CPX3DG device:zircon transport_id:3

        """;

        var device = Assert.Single(AdbClient.ParseDevices(output));

        Assert.Equal("a1b2c3d4", device.Serial);
        Assert.Equal("device", device.State);
        Assert.True(device.IsOnline);
        Assert.Equal("2405CPX3DG", device.Model);
        Assert.Equal("zircon", device.Product);
        Assert.Equal("3", device.Transport);
        Assert.Equal("2405CPX3DG (a1b2c3d4)", device.DisplayName);
    }

    [Fact]
    public void Replaces_underscores_in_model_with_spaces()
    {
        var device = Assert.Single(AdbClient.ParseDevices(
            "emulator-5554\tdevice model:Redmi_Turbo_5_Max transport_id:1"));

        Assert.Equal("Redmi Turbo 5 Max", device.Model);
    }

    [Fact]
    public void Keeps_unauthorized_and_offline_devices()
    {
        const string output = """
        List of devices attached
        serial1 unauthorized usb:1-1
        serial2 offline

        """;

        var devices = AdbClient.ParseDevices(output);

        Assert.Equal(2, devices.Count);
        Assert.False(devices[0].IsOnline);
        Assert.Equal("unauthorized", devices[0].State);
        Assert.False(devices[1].IsOnline);
        Assert.Equal("serial2", devices[1].DisplayName);
    }

    [Fact]
    public void Skips_header_and_daemon_noise()
    {
        const string output = """
        List of devices attached
        * daemon not running; starting now at tcp:5037
        * daemon started successfully
        """;

        Assert.Empty(AdbClient.ParseDevices(output));
    }

    [Fact]
    public void Empty_output_is_empty()
    {
        Assert.Empty(AdbClient.ParseDevices(string.Empty));
    }
}

public sealed class CapabilityBusTests
{
    private sealed class Provider(params string[] provides) : ICapabilityProvider
    {
        public IEnumerable<string> Provides => provides;
    }

    [Fact]
    public void Resolves_a_registered_capability()
    {
        var bus = new CapabilityBus();
        var provider = new Provider("storage", "clipboard");

        bus.Register(provider);

        Assert.True(bus.Has("storage"));
        Assert.True(bus.Has("STORAGE"));
        Assert.Equal([provider], bus.Resolve("clipboard"));
        Assert.False(bus.Has("screen"));
        Assert.Empty(bus.Resolve("screen"));
    }

    [Fact]
    public void Does_not_register_the_same_provider_twice()
    {
        var bus = new CapabilityBus();
        var provider = new Provider("storage");

        bus.Register(provider);
        bus.Register(provider);

        Assert.Single(bus.Resolve("storage"));
    }

    [Fact]
    public void Manifest_provider_exposes_its_provides_list()
    {
        var manifest = new ModuleManifest("files", "Files", 1, [], ["storage"], "files.exe");
        var bus = new CapabilityBus();

        bus.Register(new ModuleCapabilityProvider(manifest));

        Assert.True(bus.Has("storage"));
    }

    [Fact]
    public void Protocol_version_is_current()
    {
        Assert.Equal(2, ProtocolInfo.Version);
        Assert.False(string.IsNullOrWhiteSpace(ProtocolInfo.AppVersion));
    }
}
