using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LinkedIT.Core;
using LinkedIT.Core.Trust;

namespace LinkedIT.Core.Tests;

public sealed class TrustCryptoTests
{
    [Fact]
    public void Token_normalization_accepts_display_format_and_rejects_junk()
    {
        const string raw = "0123456789abcdef0123456789abcdef";
        var formatted = TrustCrypto.FormatToken(raw);

        Assert.Equal("0123-4567-89ab-cdef-0123-4567-89ab-cdef", formatted);
        Assert.True(TrustCrypto.TryNormalizeToken(formatted, out var normalized));
        Assert.Equal(raw, normalized);
        Assert.False(TrustCrypto.TryNormalizeToken("0123-4567", out _));
        Assert.False(TrustCrypto.TryNormalizeToken(raw + "z", out _));
        Assert.False(TrustCrypto.TryNormalizeToken(null, out _));
    }

    [Fact]
    public void Confirmation_code_is_symmetric_and_depends_on_both_keys_and_token()
    {
        using var pc = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var phoneA = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var phoneB = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        const string token = "00112233445566778899aabbccddeeff";

        var a = TrustCrypto.ConfirmationCode(
            pc.ExportSubjectPublicKeyInfo(), phoneA.ExportSubjectPublicKeyInfo(), token);
        var b = TrustCrypto.ConfirmationCode(
            phoneA.ExportSubjectPublicKeyInfo(), pc.ExportSubjectPublicKeyInfo(), token);

        Assert.Matches("^[0-9]{6}$", a);
        Assert.Equal(a, b);
        Assert.NotEqual(
            a,
            TrustCrypto.ConfirmationCode(
                pc.ExportSubjectPublicKeyInfo(), phoneB.ExportSubjectPublicKeyInfo(), token));
        Assert.NotEqual(
            a,
            TrustCrypto.ConfirmationCode(
                pc.ExportSubjectPublicKeyInfo(), phoneA.ExportSubjectPublicKeyInfo(),
                "ffeeddccbbaa99887766554433221100"));
    }

    [Fact]
    public void Pairing_qr_round_trips_and_rejects_bad_links()
    {
        using var pc = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicKey = pc.ExportSubjectPublicKeyInfo();
        const string token = "0123456789abcdef0123456789abcdef";

        var text = PairingQr.Build("192.168.1.20", 47321, token, publicKey, "DESKTOP & CO");

        Assert.True(PairingQr.TryParse(text, out var link, out var error), error);
        Assert.NotNull(link);
        Assert.Equal("192.168.1.20", link!.Host);
        Assert.Equal(47321, link.Port);
        Assert.Equal(token, link.Token);
        Assert.Equal(publicKey, link.PcPublicKey);
        Assert.Equal("DESKTOP & CO", link.PcName);
        Assert.Equal(ProtocolInfo.Version, link.ProtocolVersion);

        Assert.False(PairingQr.TryParse("https://example.com/pair", out _, out var wrongScheme));
        Assert.Contains("not a LinkedIT", wrongScheme);

        var mismatched = text.Replace($"v={ProtocolInfo.Version}", $"v={ProtocolInfo.Version + 1}");
        Assert.False(PairingQr.TryParse(mismatched, out _, out var versionError));
        Assert.Contains("Protocol mismatch", versionError);

        var badToken = text.Replace($"t={token}", "t=zzzz");
        Assert.False(PairingQr.TryParse(badToken, out _, out var tokenError));
        Assert.Contains("one-time code", tokenError);

        var badKey = text.Replace("&k=", "&k=AAAA");
        Assert.False(PairingQr.TryParse(badKey, out _, out var keyError));
        Assert.Contains("PC key", keyError);
    }
}

public sealed class TrustStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "linked-it-trust-" + Guid.NewGuid().ToString("N"));

    public TrustStoreTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
    }

    private string StorePath => Path.Combine(_root, "trust", "devices.json");

    [Fact]
    public void Store_persists_devices_permissions_and_reloads()
    {
        using var phone = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var key = phone.ExportSubjectPublicKeyInfo();
        var fingerprint = TrustCrypto.Fingerprint(key);
        var id = TrustCrypto.DeviceId("phone", key);
        var pairedAt = DateTimeOffset.UtcNow;

        var store = new TrustStore(StorePath);
        var saved = store.Upsert(
            id, "Gilgr's Pixel", "Pixel 8", "Android 14", Convert.ToBase64String(key), fingerprint, pairedAt);

        Assert.Equal(["clipboard", "files"], saved.Permissions);
        Assert.True(store.SetPermission(id, "clipboard", false));
        Assert.True(store.SetPermission(id, "clipboard", false)); // idempotent
        Assert.False(store.SetPermission(id, "camera", true)); // unknown permission is refused

        var reloaded = new TrustStore(StorePath);
        var device = reloaded.Find(id);
        Assert.NotNull(device);
        Assert.Equal("Gilgr's Pixel", device!.Name);
        Assert.Equal(fingerprint, device.Fingerprint);
        Assert.Equal([ "files" ], device.Permissions);
        Assert.False(device.HasPermission("clipboard"));
        Assert.Equal(pairedAt, device.PairedAt);

        // Re-pairing with the same key keeps the user's permission choices.
        var repaired = reloaded.Upsert(
            id, "Gilgr's Pixel 8", "Pixel 8", "Android 14", Convert.ToBase64String(key), fingerprint,
            DateTimeOffset.UtcNow);
        Assert.Equal([ "files" ], repaired.Permissions);
        Assert.Single(reloaded.GetAll());

        Assert.True(reloaded.Remove(id));
        Assert.False(reloaded.Remove(id));
        Assert.Empty(reloaded.GetAll());
        Assert.Empty(new TrustStore(StorePath).GetAll());
    }

    [Fact]
    public void Store_tolerates_a_corrupt_file_and_filters_unknown_permissions()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
        File.WriteAllText(StorePath, "{ not json");
        var store = new TrustStore(StorePath);
        Assert.Empty(store.GetAll());

        using var phone = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var key = phone.ExportSubjectPublicKeyInfo();
        var stored = store.Upsert(
            "phone-1234", "Phone", "Model", "Android", Convert.ToBase64String(key),
            TrustCrypto.Fingerprint(key), DateTimeOffset.UtcNow, ["files", "bogus", "FILES"]);
        Assert.Equal([ "files" ], stored.Permissions);
    }
}

public sealed class DeviceIdentityTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "linked-it-identity-" + Guid.NewGuid().ToString("N"));

    public DeviceIdentityTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
    }

    private static byte[] Protect(byte[] data) => data.Reverse().ToArray();

    private static byte[] Unprotect(byte[] data) => data.Reverse().ToArray();

    [Fact]
    public void Identity_is_created_once_and_reloaded_with_the_same_key()
    {
        var path = Path.Combine(_root, "identity.json");
        string publicKey;
        string fingerprint;
        string signature;

        using (var first = DeviceIdentity.LoadOrCreate(path, Protect, Unprotect))
        {
            publicKey = first.PublicKeyBase64;
            fingerprint = first.Fingerprint;
            signature = first.SignText("hello");

            Assert.StartsWith("pc-", first.DeviceId);
            Assert.Equal(64, fingerprint.Length);
            Assert.False(string.IsNullOrWhiteSpace(first.Name));
            Assert.True(TrustCrypto.VerifySignature(first.PublicKeySpki, Encoding.UTF8.GetBytes("hello"), signature));
            Assert.False(TrustCrypto.VerifySignature(first.PublicKeySpki, Encoding.UTF8.GetBytes("tampered"), signature));
        }

        var onDisk = File.ReadAllText(path);
        using (var doc = JsonDocument.Parse(onDisk))
        {
            Assert.Equal(publicKey, doc.RootElement.GetProperty("publicKey").GetString());
            var protectedPrivate = Convert.FromBase64String(
                doc.RootElement.GetProperty("privateKey").GetString()!);
            Assert.NotEqual(0x30, protectedPrivate[0]); // reversed by the test protector, not raw PKCS#8
        }

        using var second = DeviceIdentity.LoadOrCreate(path, Protect, Unprotect);
        Assert.Equal(publicKey, second.PublicKeyBase64);
        Assert.Equal(fingerprint, second.Fingerprint);
        Assert.True(TrustCrypto.VerifySignature(second.PublicKeySpki, Encoding.UTF8.GetBytes("hello"), signature));

        // A different protector cannot read the key and must fail rather than mint a new one.
        Assert.ThrowsAny<CryptographicException>(() => DeviceIdentity.LoadOrCreate(
            path, data => [.. data, 0], data => data));
    }
}

public sealed class PairingServerTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "linked-it-pair-" + Guid.NewGuid().ToString("N"));

    public PairingServerTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
    }

    private static byte[] Protect(byte[] data) => data;
    private static byte[] Unprotect(byte[] data) => data;

    private (PairingServer Server, TrustStore Store, DeviceIdentity Identity) CreateServer()
    {
        var identity = DeviceIdentity.LoadOrCreate(
            Path.Combine(_root, "identity-" + Guid.NewGuid().ToString("N") + ".json"), Protect, Unprotect);
        var store = new TrustStore(Path.Combine(_root, "devices-" + Guid.NewGuid().ToString("N") + ".json"));
        var server = new PairingServer(identity, store, port: 0);
        server.Start();
        return (server, store, identity);
    }

    private static async Task<JsonElement> ReadJsonAsync(StreamReader reader, int timeoutMs = 10_000)
    {
        var line = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromMilliseconds(timeoutMs));
        Assert.False(line is null, "expected a JSON line but the PC closed the connection");
        using var doc = JsonDocument.Parse(line!);
        return doc.RootElement.Clone();
    }

    private static async Task WaitForAsync(Func<bool> condition, int timeoutMs = 10_000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("condition was not met in time");
            }

            await Task.Delay(10);
        }
    }

    private static async Task<T> WaitForAsync<T>(TaskCompletionSource<T> source, int timeoutMs = 10_000) =>
        await source.Task.WaitAsync(TimeSpan.FromMilliseconds(timeoutMs));

    private static async Task<(PhonePeer Phone, TcpClient Client, StreamReader Reader, StreamWriter Writer, JsonElement Waiting)>
        BeginPairingAsync(
            PairingServer server,
            string token,
            PhonePeer? phone = null,
            string name = "Gilgr's Pixel",
            string appVersion = "0.5.0")
    {
        phone ??= new PhonePeer();
        var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", server.Port);
        var stream = client.GetStream();
        var reader = new StreamReader(stream, new UTF8Encoding(false), false, 64 * 1024, leaveOpen: true);
        var writer = new StreamWriter(stream, new UTF8Encoding(false), 64 * 1024, leaveOpen: true)
        {
            AutoFlush = true,
            NewLine = "\n"
        };

        await writer.WriteLineAsync(JsonSerializer.Serialize(new
        {
            type = "pair.hello",
            protocolVersion = ProtocolInfo.Version,
            appVersion,
            token,
            deviceId = phone.DeviceId,
            name,
            model = "Pixel 8",
            platform = "Android 14",
            publicKey = phone.PublicKeyBase64
        }));

        var reply = await ReadJsonAsync(reader);
        return (phone, client, reader, writer, reply);
    }

    [Fact]
    public async Task Pairing_pairs_phone_after_both_sides_confirm_and_stores_the_device()
    {
        var (server, store, identity) = CreateServer();
        using var _ = server;
        using var __ = identity;

        var requested = new TaskCompletionSource<PairingRequest>();
        var confirmed = new TaskCompletionSource<PairingRequest>();
        var finished = new TaskCompletionSource<(PairingRequest Request, PairingOutcome Outcome)>();
        server.PairingRequested += r => requested.TrySetResult(r);
        server.PairingPhoneConfirmed += r => confirmed.TrySetResult(r);
        server.PairingFinished += (r, o) => finished.TrySetResult((r, o));

        var offer = server.CreatePairingOffer("127.0.0.1");
        Assert.Equal(TrustCrypto.FormatToken(offer.Token), offer.TokenDisplay);
        Assert.True(offer.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(1.5));
        Assert.False(offer.IsExpired);

        var (phone, client, reader, writer, waiting) = await BeginPairingAsync(server, offer.Token);
        using var ___ = phone;
        using var ____ = client;

        Assert.Equal("pair.waiting", waiting.GetProperty("type").GetString());
        var code = waiting.GetProperty("code").GetString()!;
        var expected = TrustCrypto.ConfirmationCode(
            identity.PublicKeySpki, phone.PublicKeySpki, offer.Token);
        Assert.Equal(expected, code);
        Assert.Equal(identity.PublicKeyBase64, waiting.GetProperty("pcPublicKey").GetString());
        Assert.Equal(identity.DeviceId, waiting.GetProperty("pcDeviceId").GetString());
        Assert.Equal(identity.Name, waiting.GetProperty("pcName").GetString());
        Assert.Equal(ProtocolInfo.Version, waiting.GetProperty("protocolVersion").GetInt32());

        var pending = await WaitForAsync(requested);
        Assert.Equal(phone.DeviceId, pending.PhoneDeviceId);
        Assert.Equal("Gilgr's Pixel", pending.PhoneName);
        Assert.Equal("Pixel 8", pending.PhoneModel);
        Assert.Equal(code, pending.Code);
        Assert.True(server.PendingRequest is not null);

        // The phone shows the same 6-digit code and confirms it.
        var phoneCode = TrustCrypto.ConfirmationCode(
            phone.PublicKeySpki,
            Convert.FromBase64String(waiting.GetProperty("pcPublicKey").GetString()!),
            offer.Token);
        Assert.Equal(code, phoneCode);
        await phone.SendPairConfirmAsync(writer, offer.Token, phoneCode, identity.Fingerprint);

        var confirmedRequest = await WaitForAsync(confirmed);
        Assert.True(confirmedRequest.PhoneConfirmed);

        // The PC user approves once the phone is confirmed (order in real life may differ).
        Assert.True(server.ApprovePending());

        var accepted = await ReadJsonAsync(reader);
        Assert.Equal("pair.accepted", accepted.GetProperty("type").GetString());
        var transcript = TrustCrypto.PairAcceptTranscript(
            offer.Token, code, identity.Fingerprint, phone.Fingerprint);
        Assert.True(TrustCrypto.VerifySignature(
            identity.PublicKeySpki,
            Encoding.UTF8.GetBytes(transcript),
            accepted.GetProperty("signature").GetString()!));
        Assert.Equal(["clipboard", "files"], accepted.GetProperty("grantedPermissions")
            .EnumerateArray().Select(e => e.GetString() ?? string.Empty).ToArray());

        var (finishedRequest, outcome) = await WaitForAsync(finished);
        Assert.Equal(PairingOutcome.Approved, outcome);
        Assert.Equal(phone.DeviceId, finishedRequest.PhoneDeviceId);

        var stored = store.Find(phone.DeviceId);
        Assert.NotNull(stored);
        Assert.Equal(phone.Fingerprint, stored!.Fingerprint);
        Assert.Equal("Gilgr's Pixel", stored.Name);
        Assert.Equal(["clipboard", "files"], stored.Permissions);
        Assert.Null(server.CurrentOffer); // one-time code is consumed
        Assert.Null(server.PendingRequest);
    }

    [Fact]
    public async Task Pairing_rejects_wrong_or_expired_codes_and_bad_confirmations()
    {
        var (server, store, identity) = CreateServer();
        using var _ = server;
        using var __ = identity;

        // Wrong token.
        var offer = server.CreatePairingOffer("127.0.0.1");
        var wrongToken = TrustCrypto.CreateToken();
        var (p1, c1, r1, w1, reply1) = await BeginPairingAsync(server, wrongToken);
        using var _p1 = p1;
        using var _c1 = c1;
        Assert.Equal("pair.rejected", reply1.GetProperty("type").GetString());
        Assert.Contains("not valid", reply1.GetProperty("reason").GetString());
        c1.Close();

        // Expired code (offer replaced by an immediately expired one).
        server.CreatePairingOffer("127.0.0.1", TimeSpan.FromMilliseconds(-1));
        var (p2, c2, r2, w2, reply2) = await BeginPairingAsync(server, server.CurrentOffer?.Token ?? offer.Token);
        using var _p2 = p2;
        using var _c2 = c2;
        Assert.Equal("pair.rejected", reply2.GetProperty("type").GetString());
        Assert.Contains("expired", reply2.GetProperty("reason").GetString());
        c2.Close();

        // Fresh code, phone sends the wrong confirmation code.
        var fresh = server.CreatePairingOffer("127.0.0.1");
        var finished = new TaskCompletionSource<(PairingRequest, PairingOutcome)>();
        server.PairingFinished += (r, o) => finished.TrySetResult((r, o));

        var (p3, c3, r3, w3, waiting) = await BeginPairingAsync(server, fresh.Token);
        using var _p3 = p3;
        using var _c3 = c3;
        Assert.Equal("pair.waiting", waiting.GetProperty("type").GetString());
        var wrongCode = waiting.GetProperty("code").GetString() == "000000" ? "000001" : "000000";
        await p3.SendPairConfirmAsync(w3, fresh.Token, wrongCode, identity.Fingerprint);
        var rejected = await ReadJsonAsync(r3);
        Assert.Equal("pair.rejected", rejected.GetProperty("type").GetString());
        Assert.Contains("did not match", rejected.GetProperty("reason").GetString());
        var (_, outcome) = await WaitForAsync(finished);
        Assert.Equal(PairingOutcome.Rejected, outcome);
        c3.Close();

        // Fresh code, phone signs a different transcript (tampered signature).
        var fresh2 = server.CreatePairingOffer("127.0.0.1");
        var finished2 = new TaskCompletionSource<(PairingRequest, PairingOutcome)>();
        server.PairingFinished += (r, o) => finished2.TrySetResult((r, o));
        var (p4, c4, r4, w4, waiting2) = await BeginPairingAsync(server, fresh2.Token);
        using var _p4 = p4;
        using var _c4 = c4;
        var code2 = waiting2.GetProperty("code").GetString()!;
        await p4.SendRawConfirmAsync(w4, fresh2.Token, code2, "AAAA");
        var rejected2 = await ReadJsonAsync(r4);
        Assert.Equal("pair.rejected", rejected2.GetProperty("type").GetString());
        Assert.Contains("signature", rejected2.GetProperty("reason").GetString());
        var (_, outcome2) = await WaitForAsync(finished2);
        Assert.Equal(PairingOutcome.Rejected, outcome2);
        c4.Close();

        // Fresh code, phone sends the right code, the PC user rejects.
        var fresh3 = server.CreatePairingOffer("127.0.0.1");
        var finished3 = new TaskCompletionSource<(PairingRequest, PairingOutcome)>();
        var confirmed3 = new TaskCompletionSource<PairingRequest>();
        server.PairingFinished += (r, o) => finished3.TrySetResult((r, o));
        server.PairingPhoneConfirmed += r => confirmed3.TrySetResult(r);
        var (p5, c5, r5, w5, waiting3) = await BeginPairingAsync(server, fresh3.Token);
        using var _p5 = p5;
        using var _c5 = c5;
        var code3 = waiting3.GetProperty("code").GetString()!;
        await p5.SendPairConfirmAsync(w5, fresh3.Token, code3, identity.Fingerprint);
        await WaitForAsync(confirmed3);
        Assert.True(server.RejectPending("Not my phone."));
        var rejected3 = await ReadJsonAsync(r5);
        Assert.Equal("pair.rejected", rejected3.GetProperty("type").GetString());
        Assert.Equal("Not my phone.", rejected3.GetProperty("reason").GetString());
        var (_, outcome3) = await WaitForAsync(finished3);
        Assert.Equal(PairingOutcome.Rejected, outcome3);

        Assert.Empty(store.GetAll());
    }

    [Fact]
    public async Task Pairing_waiting_for_confirmation_expires_with_the_code()
    {
        var (server, store, identity) = CreateServer();
        using var _ = server;
        using var __ = identity;

        var offer = server.CreatePairingOffer("127.0.0.1", TimeSpan.FromMilliseconds(600));
        var (phone, client, reader, writer, waiting) = await BeginPairingAsync(server, offer.Token);
        using var ___ = phone;
        using var ____ = client;
        Assert.Equal("pair.waiting", waiting.GetProperty("type").GetString());

        // Phone never confirms and the PC never approves: the PC must give up at expiry.
        var rejected = await ReadJsonAsync(reader, 10_000);
        Assert.Equal("pair.rejected", rejected.GetProperty("type").GetString());
        Assert.Contains("expired", rejected.GetProperty("reason").GetString());
        await WaitForAsync(() => server.PendingRequest is null);
        Assert.Empty(store.GetAll());
    }

    [Fact]
    public async Task Pairing_rejects_protocol_mismatch_and_bad_identity()
    {
        var (server, store, identity) = CreateServer();
        using var _ = server;
        using var __ = identity;

        var offer = server.CreatePairingOffer("127.0.0.1");

        using (var phone = new PhonePeer())
        using (var client = new TcpClient())
        {
            await client.ConnectAsync("127.0.0.1", server.Port);
            var stream = client.GetStream();
            using var reader = new StreamReader(stream, new UTF8Encoding(false), false, 64 * 1024, leaveOpen: true);
            using var writer = new StreamWriter(stream, new UTF8Encoding(false), 64 * 1024, leaveOpen: true) { AutoFlush = true, NewLine = "\n" };
            await writer.WriteLineAsync(JsonSerializer.Serialize(new
            {
                type = "pair.hello",
                protocolVersion = ProtocolInfo.Version + 1,
                appVersion = "0.5.0",
                token = offer.Token,
                deviceId = phone.DeviceId,
                name = "Old app",
                publicKey = phone.PublicKeyBase64
            }));
            var reply = await ReadJsonAsync(reader);
            Assert.Equal("pair.rejected", reply.GetProperty("type").GetString());
            Assert.Contains("Protocol mismatch", reply.GetProperty("reason").GetString());
        }

        // deviceId that doesn't match its key is refused.
        using (var phone = new PhonePeer())
        using (var client = new TcpClient())
        {
            await client.ConnectAsync("127.0.0.1", server.Port);
            var stream = client.GetStream();
            using var reader = new StreamReader(stream, new UTF8Encoding(false), false, 64 * 1024, leaveOpen: true);
            using var writer = new StreamWriter(stream, new UTF8Encoding(false), 64 * 1024, leaveOpen: true) { AutoFlush = true, NewLine = "\n" };
            await writer.WriteLineAsync(JsonSerializer.Serialize(new
            {
                type = "pair.hello",
                protocolVersion = ProtocolInfo.Version,
                appVersion = "0.5.0",
                token = offer.Token,
                deviceId = "phone-0000000000000000",
                name = "Spoof",
                publicKey = phone.PublicKeyBase64
            }));
            var reply = await ReadJsonAsync(reader);
            Assert.Equal("pair.rejected", reply.GetProperty("type").GetString());
            Assert.Contains("identity did not match", reply.GetProperty("reason").GetString());
        }

        Assert.Empty(store.GetAll());
        Assert.NotNull(server.CurrentOffer); // failed attempts don't consume the code
    }

    [Fact]
    public async Task Session_handshake_authenticates_a_paired_phone_and_returns_encrypted_pong()
    {
        var (server, store, identity) = CreateServer();
        using var _ = server;
        using var __ = identity;

        var authenticated = new TaskCompletionSource<(TrustedDevice Device, IReadOnlyList<string> Permissions)>();
        server.SessionAuthenticated += (device, permissions) => authenticated.TrySetResult((device, permissions));

        using var phone = new PhonePeer();
        store.Upsert(
            phone.DeviceId, "Session Phone", "Pixel 8", "Android 14", phone.PublicKeyBase64,
            phone.Fingerprint, DateTimeOffset.UtcNow);

        using var session = await phone.OpenSessionAsync(server.Port);
        var accepted = await ReadJsonAsync(session.Reader);
        Assert.Equal("session.accepted", accepted.GetProperty("type").GetString());
        Assert.Equal(ProtocolInfo.Version, accepted.GetProperty("protocolVersion").GetInt32());
        Assert.Equal(phone.DeviceId, accepted.GetProperty("deviceId").GetString());
        var granted = accepted.GetProperty("grantedPermissions").EnumerateArray()
            .Select(e => e.GetString()!).ToArray();
        Assert.Equal(["clipboard", "files"], granted);
        var pcEph = accepted.GetProperty("ephPublicKey").GetString()!;
        var pcNonce = accepted.GetProperty("pcNonce").GetString()!;

        var expectedTranscript = TrustCrypto.SessionAcceptTranscript(
            phone.DeviceId, session.PhoneNonce, pcNonce, session.EphPublicKeyBase64, pcEph,
            ProtocolInfo.Version, granted);
        Assert.True(TrustCrypto.VerifySignature(
            identity.PublicKeySpki,
            Encoding.UTF8.GetBytes(expectedTranscript),
            accepted.GetProperty("signature").GetString()!));

        // Tampering with the accepted permissions breaks the PC signature.
        var tamperedTranscript = TrustCrypto.SessionAcceptTranscript(
            phone.DeviceId, session.PhoneNonce, pcNonce, session.EphPublicKeyBase64, pcEph,
            ProtocolInfo.Version, ["files"]);
        Assert.False(TrustCrypto.VerifySignature(
            identity.PublicKeySpki,
            Encoding.UTF8.GetBytes(tamperedTranscript),
            accepted.GetProperty("signature").GetString()!));

        await session.SendEncryptedPingAsync(accepted, seq: 7);
        var pongWrap = await ReadJsonAsync(session.Reader);
        Assert.Equal("session.enc", pongWrap.GetProperty("type").GetString());
        var pongPlain = session.Decrypt(accepted, pongWrap);
        using var pongDoc = JsonDocument.Parse(pongPlain);
        Assert.Equal("pong", pongDoc.RootElement.GetProperty("type").GetString());
        Assert.Equal(7, pongDoc.RootElement.GetProperty("seq").GetInt64());

        var (device, permissions) = await WaitForAsync(authenticated);
        Assert.Equal(phone.DeviceId, device.DeviceId);
        Assert.Equal(["clipboard", "files"], permissions);
        Assert.NotNull(store.Find(phone.DeviceId)!.LastSeenAt);
    }

    [Fact]
    public async Task Session_denies_unpaired_revoked_tampered_and_stops_on_tampered_ciphertext()
    {
        var (server, store, identity) = CreateServer();
        using var _ = server;
        using var __ = identity;

        using var phone = new PhonePeer();

        // Not paired.
        using (var session = await phone.OpenSessionAsync(server.Port))
        {
            var denied = await ReadJsonAsync(session.Reader);
            Assert.Equal("session.denied", denied.GetProperty("type").GetString());
            Assert.Contains("not trusted", denied.GetProperty("reason").GetString());
        }

        // Paired, then a forged hello signature.
        store.Upsert(
            phone.DeviceId, "Phone", "Pixel 8", "Android 14", phone.PublicKeyBase64,
            phone.Fingerprint, DateTimeOffset.UtcNow);
        using (var forged = await phone.OpenRawSessionAsync(server.Port, phone.DeviceId, phone.PublicKeyBase64, TrustCrypto.RandomBase64(16), "AAAA"))
        {
            var denied = await ReadJsonAsync(forged.Reader);
            Assert.Equal("session.denied", denied.GetProperty("type").GetString());
            Assert.Contains("signature", denied.GetProperty("reason").GetString());
        }

        // The stored key no longer matches the phone (different key, same claimed id).
        using var impostor = new PhonePeer();
        using (var session = await impostor.OpenRawSessionAsync(server.Port, phone.DeviceId, impostor.PublicKeyBase64, TrustCrypto.RandomBase64(16)))
        {
            // OpenRawSessionAsync signs with its own key; the store knows phone's key.
            var denied = await ReadJsonAsync(session.Reader);
            Assert.Equal("session.denied", denied.GetProperty("type").GetString());
            Assert.Contains("signature", denied.GetProperty("reason").GetString());
        }

        // Permission change is reflected in what the session grants.
        store.SetPermission(phone.DeviceId, "clipboard", false);
        var authenticated = new TaskCompletionSource<IReadOnlyList<string>>();
        server.SessionAuthenticated += (_, permissions) => authenticated.TrySetResult(permissions);
        using (var session = await phone.OpenSessionAsync(server.Port))
        {
            var accepted = await ReadJsonAsync(session.Reader);
            Assert.Equal("session.accepted", accepted.GetProperty("type").GetString());
            var granted = accepted.GetProperty("grantedPermissions").EnumerateArray()
                .Select(e => e.GetString()!).ToArray();
            Assert.Equal(["files"], granted);
            await session.SendEncryptedPingAsync(accepted, seq: 1);
            var pong = await ReadJsonAsync(session.Reader);
            Assert.Equal("session.enc", pong.GetProperty("type").GetString());
            Assert.Equal(["files"], await WaitForAsync(authenticated));

            // A tampered ciphertext kills the session without a pong or an authentication update.
            await session.SendCorruptedEncryptedAsync(accepted);
            var eof = await session.Reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Null(eof);
        }

        // Revoked device is denied.
        Assert.True(store.Remove(phone.DeviceId));
        using (var session = await phone.OpenSessionAsync(server.Port))
        {
            var denied = await ReadJsonAsync(session.Reader);
            Assert.Equal("session.denied", denied.GetProperty("type").GetString());
            Assert.Contains("not trusted", denied.GetProperty("reason").GetString());
        }
    }

    [Fact]
    public async Task Session_rejects_protocol_mismatch_and_malformed_hello()
    {
        var (server, store, identity) = CreateServer();
        using var _ = server;
        using var __ = identity;

        using var phone = new PhonePeer();
        store.Upsert(
            phone.DeviceId, "Phone", "Pixel 8", "Android 14", phone.PublicKeyBase64,
            phone.Fingerprint, DateTimeOffset.UtcNow);

        using (var session = await phone.OpenSessionAsync(server.Port, protocolVersion: ProtocolInfo.Version + 1))
        {
            var denied = await ReadJsonAsync(session.Reader);
            Assert.Equal("session.denied", denied.GetProperty("type").GetString());
            Assert.Contains("Protocol mismatch", denied.GetProperty("reason").GetString());
        }

        using (var client = new TcpClient())
        {
            await client.ConnectAsync("127.0.0.1", server.Port);
            using var writer = new StreamWriter(client.GetStream(), new UTF8Encoding(false), 1024, leaveOpen: true) { AutoFlush = true, NewLine = "\n" };
            using var reader = new StreamReader(client.GetStream(), new UTF8Encoding(false), false, 1024, leaveOpen: true);
            await writer.WriteLineAsync("{\"type\":\"session.hello\",\"protocolVersion\":" + ProtocolInfo.Version + "}");
            var denied = await ReadJsonAsync(reader);
            Assert.Equal("session.denied", denied.GetProperty("type").GetString());
            Assert.Contains("incomplete", denied.GetProperty("reason").GetString());
        }
    }

    private sealed class PhonePeer : IDisposable
    {
        public ECDsa Identity { get; } = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        public byte[] PublicKeySpki => Identity.ExportSubjectPublicKeyInfo();

        public string PublicKeyBase64 => Convert.ToBase64String(PublicKeySpki);

        public string Fingerprint => TrustCrypto.Fingerprint(PublicKeySpki);

        public string DeviceId => TrustCrypto.DeviceId("phone", PublicKeySpki);

        public string PhoneNonce => TrustCrypto.RandomBase64(TrustCrypto.NonceBytes);

        public void Dispose() => Identity.Dispose();

        public Task SendPairConfirmAsync(
            StreamWriter writer, string token, string code, string pcFingerprint)
        {
            var transcript = TrustCrypto.PairConfirmTranscript(token, code, pcFingerprint, Fingerprint);
            var signature = Convert.ToBase64String(Identity.SignData(
                Encoding.UTF8.GetBytes(transcript), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));
            return writer.WriteLineAsync(JsonSerializer.Serialize(new
            {
                type = "pair.confirm",
                token,
                code,
                signature
            }));
        }

        public Task SendRawConfirmAsync(StreamWriter writer, string token, string code, string signature) =>
            writer.WriteLineAsync(JsonSerializer.Serialize(new
            {
                type = "pair.confirm",
                token,
                code,
                signature
            }));

        public async Task<PhoneSession> OpenSessionAsync(int port, int? protocolVersion = null)
        {
            var nonce = PhoneNonce;
            var eph = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
            var ephBase64 = Convert.ToBase64String(eph.ExportSubjectPublicKeyInfo());
            var version = protocolVersion ?? ProtocolInfo.Version;
            var transcript = TrustCrypto.SessionHelloTranscript(DeviceId, nonce, ephBase64, version, "0.5.0");
            var signature = Convert.ToBase64String(Identity.SignData(
                Encoding.UTF8.GetBytes(transcript), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));

            var session = await OpenSocketAsync(port, eph, nonce, ephBase64);
            await session.Writer.WriteLineAsync(JsonSerializer.Serialize(new
            {
                type = "session.hello",
                protocolVersion = version,
                appVersion = "0.5.0",
                deviceId = DeviceId,
                nonce,
                ephPublicKey = ephBase64,
                signature
            }));
            return session;
        }

        public async Task<PhoneSession> OpenRawSessionAsync(
            int port, string deviceId, string ephBase64, string nonce, string? signature = null)
        {
            var session = await OpenSocketAsync(port, null, nonce, ephBase64);
            var transcript = TrustCrypto.SessionHelloTranscript(deviceId, nonce, ephBase64, ProtocolInfo.Version, "0.5.0");
            var signed = signature ?? Convert.ToBase64String(Identity.SignData(
                Encoding.UTF8.GetBytes(transcript), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));
            await session.Writer.WriteLineAsync(JsonSerializer.Serialize(new
            {
                type = "session.hello",
                protocolVersion = ProtocolInfo.Version,
                appVersion = "0.5.0",
                deviceId,
                nonce,
                ephPublicKey = ephBase64,
                signature = signed
            }));
            return session;
        }

        private static async Task<PhoneSession> OpenSocketAsync(
            int port, ECDiffieHellman? eph, string nonce, string ephBase64)
        {
            var client = new TcpClient();
            await client.ConnectAsync("127.0.0.1", port);
            var stream = client.GetStream();
            var reader = new StreamReader(stream, new UTF8Encoding(false), false, 64 * 1024, leaveOpen: true);
            var writer = new StreamWriter(stream, new UTF8Encoding(false), 64 * 1024, leaveOpen: true)
            {
                AutoFlush = true,
                NewLine = "\n"
            };
            return new PhoneSession(client, reader, writer, eph, nonce, ephBase64);
        }

        internal sealed class PhoneSession : IDisposable
        {
            public PhoneSession(
                TcpClient client, StreamReader reader, StreamWriter writer,
                ECDiffieHellman? eph, string phoneNonce, string ephPublicKeyBase64)
            {
                Client = client;
                Reader = reader;
                Writer = writer;
                Eph = eph;
                PhoneNonce = phoneNonce;
                EphPublicKeyBase64 = ephPublicKeyBase64;
            }

            public TcpClient Client { get; }

            public StreamReader Reader { get; }

            public StreamWriter Writer { get; }

            public ECDiffieHellman? Eph { get; }

            public string PhoneNonce { get; }

            public string EphPublicKeyBase64 { get; }

            public async Task SendEncryptedPingAsync(JsonElement accepted, long seq)
            {
                var (key, aad) = DeriveFromAccepted(accepted);
                var plaintext = JsonSerializer.SerializeToUtf8Bytes(new { type = "ping", seq });
                var (iv, data) = TrustCrypto.AesGcmEncrypt(
                    key, TrustCrypto.RandomBytes(TrustCrypto.GcmNonceBytes), plaintext, aad);
                await Writer.WriteLineAsync(JsonSerializer.Serialize(new
                {
                    type = "session.enc",
                    iv,
                    data
                }));
            }

            public async Task SendCorruptedEncryptedAsync(JsonElement accepted)
            {
                var (key, aad) = DeriveFromAccepted(accepted);
                var plaintext = JsonSerializer.SerializeToUtf8Bytes(new { type = "ping", seq = 99 });
                var (iv, data) = TrustCrypto.AesGcmEncrypt(
                    key, TrustCrypto.RandomBytes(TrustCrypto.GcmNonceBytes), plaintext, aad);
                var bytes = Convert.FromBase64String(data);
                bytes[^1] ^= 0xFF;
                await Writer.WriteLineAsync(JsonSerializer.Serialize(new
                {
                    type = "session.enc",
                    iv,
                    data = Convert.ToBase64String(bytes)
                }));
            }

            public byte[] Decrypt(JsonElement accepted, JsonElement wrapped)
            {
                var (key, aad) = DeriveFromAccepted(accepted);
                return TrustCrypto.AesGcmDecrypt(
                    key,
                    wrapped.GetProperty("iv").GetString()!,
                    wrapped.GetProperty("data").GetString()!,
                    aad);
            }

            private (byte[] Key, byte[] Aad) DeriveFromAccepted(JsonElement accepted)
            {
                var pcEph = Convert.FromBase64String(accepted.GetProperty("ephPublicKey").GetString()!);
                var pcNonce = accepted.GetProperty("pcNonce").GetString()!;
                var granted = accepted.GetProperty("grantedPermissions").EnumerateArray()
                    .Select(e => e.GetString()!).ToArray();
                var transcript = TrustCrypto.SessionKeyTranscript(
                    accepted.GetProperty("deviceId").GetString()!, PhoneNonce, pcNonce,
                    EphPublicKeyBase64, Convert.ToBase64String(pcEph), ProtocolInfo.Version, granted);
                var shared = TrustCrypto.DeriveEcdhSecret(Eph!, pcEph);
                return (TrustCrypto.DeriveSessionKey(shared, transcript), TrustCrypto.TranscriptDigest(transcript));
            }

            public void Dispose()
            {
                Writer.Dispose();
                Reader.Dispose();
                Client.Dispose();
                Eph?.Dispose();
            }
        }
    }
}
