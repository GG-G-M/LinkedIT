using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LinkedIT.Core.Trust;

public enum PairingOutcome
{
    Approved,
    Rejected,
    Cancelled,
    Expired
}

/// <summary>A phone waiting for the user to approve the 6-digit code on the PC.</summary>
public sealed class PairingRequest
{
    public PairingRequest(
        string token,
        string phoneDeviceId,
        string phoneName,
        string phoneModel,
        string phonePlatform,
        string phoneAppVersion,
        byte[] phonePublicKey,
        string code,
        DateTimeOffset expiresAt)
    {
        Token = token;
        PhoneDeviceId = phoneDeviceId;
        PhoneName = phoneName;
        PhoneModel = phoneModel;
        PhonePlatform = phonePlatform;
        PhoneAppVersion = phoneAppVersion;
        PhonePublicKey = phonePublicKey;
        PhonePublicKeyBase64 = Convert.ToBase64String(phonePublicKey);
        PhoneFingerprint = TrustCrypto.Fingerprint(phonePublicKey);
        Code = code;
        ExpiresAt = expiresAt;
    }

    public string Token { get; }

    public string PhoneDeviceId { get; }

    public string PhoneName { get; }

    public string PhoneModel { get; }

    public string PhonePlatform { get; }

    public string PhoneAppVersion { get; }

    public byte[] PhonePublicKey { get; }

    public string PhonePublicKeyBase64 { get; }

    public string PhoneFingerprint { get; }

    public string Code { get; }

    public string CodeDisplay => TrustCrypto.FormatCode(Code);

    public DateTimeOffset ExpiresAt { get; }

    public bool PhoneConfirmed { get; private set; }

    internal void MarkPhoneConfirmed() => PhoneConfirmed = true;
}

/// <summary>
/// The always-on PC listener: same-Wi-Fi pairing (one-time expiring QR token and
/// 6-digit confirmation from both keys) and mutually authenticated session
/// handshakes. It enforces the local trust store and never accepts an unpaired
/// device for a session.
/// </summary>
public sealed class PairingServer : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly DeviceIdentity _identity;
    private readonly TrustStore _store;
    private readonly int _requestedPort;
    private readonly object _gate = new();
    private readonly object _offerGate = new();

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private PairingOffer? _offer;
    private PairingRequest? _pending;
    private TaskCompletionSource<PairingDecision>? _pendingDecision;
    private bool _disposed;

    public PairingServer(DeviceIdentity identity, TrustStore store, int port = ProtocolInfo.PairingPort)
    {
        _identity = identity;
        _store = store;
        _requestedPort = port;
        Port = port;
    }

    public int Port { get; private set; }

    public bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                return _listener is not null;
            }
        }
    }

    public PairingOffer? CurrentOffer
    {
        get
        {
            lock (_offerGate)
            {
                return _offer;
            }
        }
    }

    public PairingRequest? PendingRequest
    {
        get
        {
            lock (_gate)
            {
                return _pending;
            }
        }
    }

    public event Action<PairingOffer?>? OfferChanged;

    public event Action<PairingRequest>? PairingRequested;

    public event Action<PairingRequest>? PairingPhoneConfirmed;

    public event Action<PairingRequest, PairingOutcome>? PairingFinished;

    public event Action<TrustedDevice, IReadOnlyList<string>>? SessionAuthenticated;

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_gate)
        {
            if (_listener is not null)
            {
                return;
            }

            TcpListener listener;
            try
            {
                listener = new TcpListener(IPAddress.Any, _requestedPort);
                listener.Start();
            }
            catch (SocketException) when (_requestedPort != 0)
            {
                // The preferred port is taken (another LinkedIT or service); take any free port.
                listener = new TcpListener(IPAddress.Any, 0);
                listener.Start();
            }

            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var cts = new CancellationTokenSource();
            _listener = listener;
            _cts = cts;
            _ = Task.Run(() => AcceptLoopAsync(listener, cts.Token));
        }
    }

    public void Stop()
    {
        TcpListener? listener;
        lock (_gate)
        {
            listener = _listener;
            _listener = null;
            _cts?.Cancel();
            _pendingDecision?.TrySetResult(new PairingDecision(false, "The PC stopped listening."));
        }

        try
        {
            listener?.Stop();
        }
        catch (SocketException)
        {
            // Already closed.
        }
    }

    public PairingOffer CreatePairingOffer(string host, TimeSpan? lifetime = null)
    {
        var token = TrustCrypto.CreateToken();
        var expiresAt = DateTimeOffset.UtcNow.Add(lifetime ?? ProtocolInfo.PairingLifetime);
        var offer = new PairingOffer(
            string.IsNullOrWhiteSpace(host) ? "127.0.0.1" : host.Trim(),
            Port,
            token,
            _identity.PublicKeySpki.ToArray(),
            _identity.Name,
            expiresAt);

        lock (_offerGate)
        {
            _offer = offer;
        }

        OfferChanged?.Invoke(offer);
        return offer;
    }

    /// <summary>Drops the active QR code so it can no longer be used.</summary>
    public void ClearOffer()
    {
        var cleared = false;
        lock (_offerGate)
        {
            if (_offer is not null)
            {
                _offer = null;
                cleared = true;
            }
        }

        if (cleared)
        {
            OfferChanged?.Invoke(null);
        }
    }

    /// <summary>Clears the active QR token if it has expired. Returns true when one was cleared.</summary>
    public bool ExpireOfferIfStale()
    {
        var cleared = false;
        lock (_offerGate)
        {
            if (_offer is not null && _offer.IsExpired)
            {
                _offer = null;
                cleared = true;
            }
        }

        if (cleared)
        {
            OfferChanged?.Invoke(null);
        }

        return cleared;
    }

    public bool ApprovePending()
    {
        TaskCompletionSource<PairingDecision>? decision;
        lock (_gate)
        {
            decision = _pendingDecision;
        }

        return decision?.TrySetResult(new PairingDecision(true, null)) == true;
    }

    public bool RejectPending(string reason = "Pairing was rejected on the PC.")
    {
        TaskCompletionSource<PairingDecision>? decision;
        lock (_gate)
        {
            decision = _pendingDecision;
        }

        return decision?.TrySetResult(new PairingDecision(false, reason)) == true;
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    break;
                }

                continue;
            }

            _ = Task.Run(() => HandleClientAsync(client, cancellationToken), CancellationToken.None);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
    {
        client.NoDelay = true;
        using (client)
        {
            try
            {
                using var stream = client.GetStream();
                using var reader = new StreamReader(
                    stream,
                    new UTF8Encoding(false),
                    detectEncodingFromByteOrderMarks: false,
                    bufferSize: 64 * 1024,
                    leaveOpen: true);
                using var writer = new StreamWriter(
                    stream,
                    new UTF8Encoding(false),
                    bufferSize: 64 * 1024,
                    leaveOpen: true)
                {
                    AutoFlush = true,
                    NewLine = "\n"
                };

                var first = await reader.ReadLineAsync()
                    .WaitAsync(TimeSpan.FromSeconds(15), cancellationToken)
                    .ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(first) || first.Length > 64 * 1024)
                {
                    return;
                }

                using var document = JsonDocument.Parse(first);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    return;
                }

                var type = GetString(root, "type");
                switch (type)
                {
                    case "pair.hello":
                        await HandlePairAsync(root, reader, writer, cancellationToken).ConfigureAwait(false);
                        break;
                    case "session.hello":
                        await HandleSessionAsync(root, reader, writer, cancellationToken).ConfigureAwait(false);
                        break;
                    default:
                        await TrySendAsync(
                            writer,
                            new { type = "error", reason = "Unknown message type." },
                            cancellationToken).ConfigureAwait(false);
                        break;
                }
            }
            catch (Exception ex) when (
                ex is IOException or SocketException or OperationCanceledException or
                    ObjectDisposedException or TimeoutException or JsonException or
                    InvalidOperationException or CryptographicException or FormatException)
            {
                // A malformed or interrupted client never takes the listener down.
            }
        }
    }

    private async Task HandlePairAsync(
        JsonElement root,
        StreamReader reader,
        StreamWriter writer,
        CancellationToken cancellationToken)
    {
        PairingRequest? request = null;
        var outcome = PairingOutcome.Cancelled;
        var sentFinal = false;

        try
        {
            var protocolVersion = GetInt(root, "protocolVersion") ?? 0;
            if (protocolVersion != ProtocolInfo.Version)
            {
                await TrySendAsync(writer, new
                {
                    type = "pair.rejected",
                    reason = $"Protocol mismatch: the PC is LinkedIT protocol v{ProtocolInfo.Version}, the phone is v{protocolVersion}. Update both apps."
                }, cancellationToken).ConfigureAwait(false);
                return;
            }

            var appVersion = GetString(root, "appVersion") ?? "unknown";
            var rawToken = GetString(root, "token") ?? string.Empty;
            if (!TrustCrypto.TryNormalizeToken(rawToken, out var token))
            {
                await SendPairRejectedAsync(writer, "The pairing code is not valid.", cancellationToken).ConfigureAwait(false);
                return;
            }

            var pcPublicKey = _identity.PublicKeySpki;
            byte[]? phonePublicKey = null;
            var rawPhoneKey = GetString(root, "publicKey");
            if (!string.IsNullOrWhiteSpace(rawPhoneKey))
            {
                try
                {
                    phonePublicKey = Convert.FromBase64String(rawPhoneKey);
                }
                catch (FormatException)
                {
                    phonePublicKey = null;
                }
            }

            if (phonePublicKey is null || !TrustCrypto.ValidateEcPublicKey(phonePublicKey))
            {
                await SendPairRejectedAsync(writer, "The phone did not send a valid identity key.", cancellationToken).ConfigureAwait(false);
                return;
            }

            var canonicalPhoneId = TrustCrypto.DeviceId("phone", phonePublicKey);
            var suppliedPhoneId = GetString(root, "deviceId");
            if (!string.IsNullOrWhiteSpace(suppliedPhoneId) &&
                !string.Equals(suppliedPhoneId, canonicalPhoneId, StringComparison.Ordinal))
            {
                await SendPairRejectedAsync(writer, "The phone's device identity did not match its key.", cancellationToken).ConfigureAwait(false);
                return;
            }

            PairingOffer? offer;
            lock (_offerGate)
            {
                offer = _offer;
            }

            if (offer is null || offer.IsExpired)
            {
                ExpireOfferIfStale();
                await SendPairRejectedAsync(writer, "The pairing code expired. Generate a new code on the PC.", cancellationToken).ConfigureAwait(false);
                return;
            }

            if (!TrustCrypto.FixedTimeEquals(token, offer.Token))
            {
                await SendPairRejectedAsync(writer, "That pairing code is not valid. Check the code on the PC.", cancellationToken).ConfigureAwait(false);
                return;
            }

            var phoneName = CleanName(GetString(root, "name"), "Phone");
            var phoneModel = CleanName(GetString(root, "model"), string.Empty);
            var phonePlatform = CleanName(GetString(root, "platform"), "Android");
            var code = TrustCrypto.ConfirmationCode(pcPublicKey, phonePublicKey, token);
            var expiresAt = offer.ExpiresAt;

            var candidate = new PairingRequest(
                token,
                canonicalPhoneId,
                phoneName,
                phoneModel,
                phonePlatform,
                appVersion,
                phonePublicKey,
                code,
                expiresAt);

            TaskCompletionSource<PairingDecision> decisionSource;
            lock (_gate)
            {
                if (_pending is not null)
                {
                    _ = SendPairRejectedAsync(
                        writer,
                        "The PC is already waiting to confirm another pairing.",
                        cancellationToken);
                    return;
                }

                decisionSource = new TaskCompletionSource<PairingDecision>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                _pending = candidate;
                _pendingDecision = decisionSource;
            }

            request = candidate;

            await TrySendAsync(writer, new
            {
                type = "pair.waiting",
                protocolVersion = ProtocolInfo.Version,
                pcName = _identity.Name,
                pcDeviceId = _identity.DeviceId,
                pcPublicKey = _identity.PublicKeyBase64,
                code,
                expiresAt = expiresAt.ToString("o")
            }, cancellationToken).ConfigureAwait(false);

            PairingRequested?.Invoke(candidate);

            var readTask = reader.ReadLineAsync();
            PairingDecision? pcDecision = null;
            var phoneConfirmed = false;

            while (true)
            {
                if (phoneConfirmed && pcDecision is { Approved: true })
                {
                    break;
                }

                if (pcDecision is { Approved: false })
                {
                    outcome = PairingOutcome.Rejected;
                    await SendPairRejectedAsync(
                        writer,
                        pcDecision.Reason ?? "Pairing was rejected on the PC.",
                        cancellationToken).ConfigureAwait(false);
                    sentFinal = true;
                    return;
                }

                var remaining = expiresAt - DateTimeOffset.UtcNow;
                if (remaining <= TimeSpan.Zero)
                {
                    outcome = PairingOutcome.Expired;
                    await SendPairRejectedAsync(
                        writer,
                        "The pairing code expired. Generate a new code on the PC.",
                        cancellationToken).ConfigureAwait(false);
                    sentFinal = true;
                    return;
                }

                if (cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                var waits = new List<Task>();
                if (!phoneConfirmed)
                {
                    waits.Add(readTask);
                }

                if (pcDecision is null)
                {
                    waits.Add(decisionSource.Task);
                }

                waits.Add(Task.Delay(remaining, cancellationToken));

                Task completed;
                try
                {
                    completed = await Task.WhenAny(waits).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                if (completed == decisionSource.Task)
                {
                    pcDecision = await decisionSource.Task.ConfigureAwait(false);
                    continue;
                }

                if (!phoneConfirmed && completed == readTask)
                {
                    string? line;
                    try
                    {
                        line = await readTask.ConfigureAwait(false);
                    }
                    catch (IOException)
                    {
                        line = null;
                    }

                    if (line is null)
                    {
                        outcome = PairingOutcome.Cancelled;
                        return;
                    }

                    var message = await ProcessPairMessageAsync(
                        line,
                        candidate,
                        writer,
                        cancellationToken).ConfigureAwait(false);

                    switch (message.Kind)
                    {
                        case PairMessageKind.Confirmed:
                            phoneConfirmed = true;
                            candidate.MarkPhoneConfirmed();
                            PairingPhoneConfirmed?.Invoke(candidate);
                            break;
                        case PairMessageKind.Cancelled:
                            outcome = PairingOutcome.Cancelled;
                            await SendPairRejectedAsync(
                                writer,
                                message.Reason ?? "Pairing was cancelled on the phone.",
                                cancellationToken).ConfigureAwait(false);
                            sentFinal = true;
                            return;
                        case PairMessageKind.Rejected:
                            outcome = PairingOutcome.Rejected;
                            await SendPairRejectedAsync(
                                writer,
                                message.Reason ?? "The confirmation did not match.",
                                cancellationToken).ConfigureAwait(false);
                            sentFinal = true;
                            return;
                        default:
                            readTask = reader.ReadLineAsync();
                            break;
                    }

                    continue;
                }

                // The delay finished; the top of the loop notices the expiry.
            }

            if (!phoneConfirmed || pcDecision is not { Approved: true })
            {
                return;
            }

            var existing = _store.Find(candidate.PhoneDeviceId);
            var trusted = _store.Upsert(
                candidate.PhoneDeviceId,
                candidate.PhoneName,
                candidate.PhoneModel,
                candidate.PhonePlatform,
                candidate.PhonePublicKeyBase64,
                candidate.PhoneFingerprint,
                DateTimeOffset.UtcNow,
                existing?.Permissions);

            var acceptTranscript = TrustCrypto.PairAcceptTranscript(
                candidate.Token,
                candidate.Code,
                _identity.Fingerprint,
                candidate.PhoneFingerprint);
            var acceptSignature = _identity.SignText(acceptTranscript);

            await TrySendAsync(writer, new
            {
                type = "pair.accepted",
                protocolVersion = ProtocolInfo.Version,
                pcName = _identity.Name,
                pcDeviceId = _identity.DeviceId,
                pcPublicKey = _identity.PublicKeyBase64,
                code = candidate.Code,
                grantedPermissions = trusted.Permissions.ToArray(),
                signature = acceptSignature
            }, cancellationToken).ConfigureAwait(false);

            outcome = PairingOutcome.Approved;
            sentFinal = true;
        }
        catch (Exception ex) when (
            ex is IOException or SocketException or OperationCanceledException or
                ObjectDisposedException or TimeoutException or CryptographicException or
                FormatException)
        {
            outcome = PairingOutcome.Cancelled;
        }
        finally
        {
            if (request is not null)
            {
                var offerCleared = false;
                lock (_gate)
                {
                    if (ReferenceEquals(_pending, request))
                    {
                        _pending = null;
                        _pendingDecision = null;
                    }
                }

                lock (_offerGate)
                {
                    if (_offer is not null &&
                        TrustCrypto.FixedTimeEquals(_offer.Token, request.Token))
                    {
                        _offer = null;
                        offerCleared = true;
                    }
                }

                if (offerCleared)
                {
                    OfferChanged?.Invoke(null);
                }

                if (outcome == PairingOutcome.Approved && !sentFinal)
                {
                    outcome = PairingOutcome.Cancelled;
                }

                PairingFinished?.Invoke(request, outcome);
            }
        }
    }

    private async Task<PairMessageResult> ProcessPairMessageAsync(
        string line,
        PairingRequest request,
        StreamWriter writer,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(line) || line.Length > 64 * 1024)
        {
            return new PairMessageResult(PairMessageKind.Ignored, null);
        }

        using var document = JsonDocument.Parse(line);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            return new PairMessageResult(PairMessageKind.Ignored, null);
        }

        var type = GetString(root, "type");
        if (string.Equals(type, "pair.cancel", StringComparison.Ordinal))
        {
            return new PairMessageResult(PairMessageKind.Cancelled, "Pairing was cancelled on the phone.");
        }

        if (!string.Equals(type, "pair.confirm", StringComparison.Ordinal))
        {
            return new PairMessageResult(PairMessageKind.Ignored, null);
        }

        var rawToken = GetString(root, "token") ?? string.Empty;
        var code = GetString(root, "code") ?? string.Empty;
        var signature = GetString(root, "signature") ?? string.Empty;

        if (!TrustCrypto.TryNormalizeToken(rawToken, out var token) ||
            !TrustCrypto.FixedTimeEquals(token, request.Token))
        {
            return new PairMessageResult(PairMessageKind.Rejected, "The pairing token changed. Start again with a new code.");
        }

        if (!string.Equals(code, request.Code, StringComparison.Ordinal))
        {
            return new PairMessageResult(PairMessageKind.Rejected, "The confirmation code did not match the PC. Pairing was cancelled.");
        }

        var transcript = TrustCrypto.PairConfirmTranscript(
            request.Token,
            request.Code,
            _identity.Fingerprint,
            request.PhoneFingerprint);
        if (!TrustCrypto.VerifySignature(
                request.PhonePublicKey,
                Encoding.UTF8.GetBytes(transcript),
                signature))
        {
            return new PairMessageResult(PairMessageKind.Rejected, "The phone's confirmation signature was not valid. Pairing was cancelled.");
        }

        return new PairMessageResult(PairMessageKind.Confirmed, null);
    }

    private async Task HandleSessionAsync(
        JsonElement root,
        StreamReader reader,
        StreamWriter writer,
        CancellationToken cancellationToken)
    {
        try
        {
            var protocolVersion = GetInt(root, "protocolVersion") ?? 0;
            if (protocolVersion != ProtocolInfo.Version)
            {
                await SendSessionDeniedAsync(
                    writer,
                    $"Protocol mismatch: the PC is LinkedIT protocol v{ProtocolInfo.Version}, the phone is v{protocolVersion}. Update both apps.",
                    cancellationToken).ConfigureAwait(false);
                return;
            }

            var deviceId = GetString(root, "deviceId") ?? string.Empty;
            var nonce = GetString(root, "nonce") ?? string.Empty;
            var phoneEphBase64 = GetString(root, "ephPublicKey") ?? string.Empty;
            var signature = GetString(root, "signature") ?? string.Empty;
            var appVersion = GetString(root, "appVersion") ?? "unknown";

            if (deviceId.Length == 0 || nonce.Length == 0 ||
                phoneEphBase64.Length == 0 || signature.Length == 0)
            {
                await SendSessionDeniedAsync(writer, "The session request was incomplete.", cancellationToken).ConfigureAwait(false);
                return;
            }

            var device = _store.Find(deviceId);
            if (device is null)
            {
                await SendSessionDeniedAsync(
                    writer,
                    "This device is not trusted. Pair it from LinkedIT Settings on the PC first.",
                    cancellationToken).ConfigureAwait(false);
                return;
            }

            byte[] devicePublicKey;
            try
            {
                devicePublicKey = Convert.FromBase64String(device.PublicKey);
            }
            catch (FormatException)
            {
                await SendSessionDeniedAsync(writer, "The stored device key is damaged. Pair the phone again.", cancellationToken).ConfigureAwait(false);
                return;
            }

            var helloTranscript = TrustCrypto.SessionHelloTranscript(
                deviceId,
                nonce,
                phoneEphBase64,
                protocolVersion,
                appVersion);
            if (!TrustCrypto.VerifySignature(
                    devicePublicKey,
                    Encoding.UTF8.GetBytes(helloTranscript),
                    signature))
            {
                await SendSessionDeniedAsync(writer, "The session signature was not valid.", cancellationToken).ConfigureAwait(false);
                return;
            }

            byte[] phoneEph;
            try
            {
                phoneEph = Convert.FromBase64String(phoneEphBase64);
            }
            catch (FormatException)
            {
                await SendSessionDeniedAsync(writer, "The phone's session key was not valid.", cancellationToken).ConfigureAwait(false);
                return;
            }

            if (!TrustCrypto.ValidateEcPublicKey(phoneEph))
            {
                await SendSessionDeniedAsync(writer, "The phone's session key was not valid.", cancellationToken).ConfigureAwait(false);
                return;
            }

            var granted = device.Permissions
                .Where(p => TrustStore.KnownPermissions.Contains(p, StringComparer.OrdinalIgnoreCase))
                .Select(p => p.ToLowerInvariant())
                .Distinct(StringComparer.Ordinal)
                .OrderBy(p => p, StringComparer.Ordinal)
                .ToArray();

            using var ecdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
            var pcEphSpki = ecdh.ExportSubjectPublicKeyInfo();
            var pcEphBase64 = Convert.ToBase64String(pcEphSpki);
            var pcNonce = TrustCrypto.RandomBase64(TrustCrypto.NonceBytes);

            byte[] sharedSecret;
            try
            {
                sharedSecret = TrustCrypto.DeriveEcdhSecret(ecdh, phoneEph);
            }
            catch (CryptographicException)
            {
                await SendSessionDeniedAsync(writer, "Could not establish the session key.", cancellationToken).ConfigureAwait(false);
                return;
            }

            var acceptTranscript = TrustCrypto.SessionAcceptTranscript(
                deviceId,
                nonce,
                pcNonce,
                phoneEphBase64,
                pcEphBase64,
                protocolVersion,
                granted);
            var acceptSignature = _identity.SignText(acceptTranscript);

            await TrySendAsync(writer, new
            {
                type = "session.accepted",
                protocolVersion = ProtocolInfo.Version,
                deviceId,
                pcName = _identity.Name,
                pcNonce,
                ephPublicKey = pcEphBase64,
                grantedPermissions = granted,
                signature = acceptSignature
            }, cancellationToken).ConfigureAwait(false);

            var sessionTranscript = TrustCrypto.SessionKeyTranscript(
                deviceId,
                nonce,
                pcNonce,
                phoneEphBase64,
                pcEphBase64,
                protocolVersion,
                granted);
            var sessionKey = TrustCrypto.DeriveSessionKey(sharedSecret, sessionTranscript);
            var associatedData = TrustCrypto.TranscriptDigest(sessionTranscript);
            var authenticated = false;

            while (true)
            {
                string? line;
                try
                {
                    line = await reader.ReadLineAsync()
                        .WaitAsync(TimeSpan.FromSeconds(30), cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    break;
                }

                if (line is null)
                {
                    break;
                }

                if (string.IsNullOrWhiteSpace(line) || line.Length > 64 * 1024)
                {
                    continue;
                }

                using var messageDoc = JsonDocument.Parse(line);
                var messageRoot = messageDoc.RootElement;
                if (messageRoot.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var type = GetString(messageRoot, "type");
                if (string.Equals(type, "session.goodbye", StringComparison.Ordinal))
                {
                    break;
                }

                if (!string.Equals(type, "session.enc", StringComparison.Ordinal))
                {
                    continue;
                }

                var iv = GetString(messageRoot, "iv") ?? string.Empty;
                var data = GetString(messageRoot, "data") ?? string.Empty;
                byte[] plaintext;
                try
                {
                    plaintext = TrustCrypto.AesGcmDecrypt(sessionKey, iv, data, associatedData);
                }
                catch (Exception ex) when (ex is CryptographicException or FormatException)
                {
                    break;
                }

                using var innerDoc = JsonDocument.Parse(plaintext);
                var innerRoot = innerDoc.RootElement;
                if (innerRoot.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var innerType = GetString(innerRoot, "type");
                if (string.Equals(innerType, "goodbye", StringComparison.Ordinal))
                {
                    break;
                }

                if (!string.Equals(innerType, "ping", StringComparison.Ordinal))
                {
                    continue;
                }

                var seq = GetLong(innerRoot, "seq") ?? 0;
                var pongJson = JsonSerializer.Serialize(new { type = "pong", seq }, JsonOptions);
                var (pongIv, pongData) = TrustCrypto.AesGcmEncrypt(
                    sessionKey,
                    TrustCrypto.RandomBytes(TrustCrypto.GcmNonceBytes),
                    Encoding.UTF8.GetBytes(pongJson),
                    associatedData);
                await TrySendAsync(writer, new
                {
                    type = "session.enc",
                    iv = pongIv,
                    data = pongData
                }, cancellationToken).ConfigureAwait(false);

                if (!authenticated)
                {
                    authenticated = true;
                    var touched = _store.Touch(deviceId, DateTimeOffset.UtcNow) ?? device;
                    SessionAuthenticated?.Invoke(touched, granted);
                }
            }
        }
        catch (Exception ex) when (
            ex is IOException or SocketException or OperationCanceledException or
                ObjectDisposedException or TimeoutException or JsonException or
                CryptographicException or FormatException)
        {
            // Session ended; nothing to clean up in the store.
        }
    }

    private static Task SendPairRejectedAsync(
        StreamWriter writer,
        string reason,
        CancellationToken cancellationToken) =>
        TrySendAsync(writer, new { type = "pair.rejected", reason }, cancellationToken);

    private static Task SendSessionDeniedAsync(
        StreamWriter writer,
        string reason,
        CancellationToken cancellationToken) =>
        TrySendAsync(writer, new { type = "session.denied", reason }, cancellationToken);

    private static async Task TrySendAsync(
        StreamWriter writer,
        object message,
        CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            await writer.WriteLineAsync(JsonSerializer.Serialize(message, JsonOptions))
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException)
        {
            // The client went away; the caller's loop notices on the next read.
        }
    }

    private static string CleanName(string? value, string fallback)
    {
        var trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return fallback;
        }

        return trimmed.Length <= 64 ? trimmed : trimmed[..64];
    }

    private static string? GetString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int? GetInt(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number))
        {
            return number;
        }

        return value.ValueKind == JsonValueKind.String &&
               int.TryParse(value.GetString(), out var parsed)
            ? parsed
            : null;
    }

    private static long? GetLong(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number))
        {
            return number;
        }

        return null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop();
    }

    private sealed record PairingDecision(bool Approved, string? Reason);

    private enum PairMessageKind
    {
        Ignored,
        Confirmed,
        Cancelled,
        Rejected
    }

    private sealed record PairMessageResult(PairMessageKind Kind, string? Reason);
}
