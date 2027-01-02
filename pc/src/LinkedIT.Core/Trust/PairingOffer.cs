using System.Globalization;

namespace LinkedIT.Core.Trust;

/// <summary>A QR pairing link parsed from the code shown on the PC.</summary>
public sealed record PairingLink(
    string Host,
    int Port,
    string Token,
    byte[] PcPublicKey,
    string PcName,
    int ProtocolVersion);

/// <summary>One-time pairing code and the QR payload shown on the PC.</summary>
public sealed class PairingOffer
{
    public PairingOffer(
        string host,
        int port,
        string token,
        byte[] pcPublicKey,
        string pcName,
        DateTimeOffset expiresAt)
    {
        Host = host;
        Port = port;
        Token = token;
        PcPublicKey = pcPublicKey;
        PcName = pcName;
        ExpiresAt = expiresAt;
    }

    public string Host { get; }

    public int Port { get; }

    public string Token { get; }

    public byte[] PcPublicKey { get; }

    public string PcName { get; }

    public DateTimeOffset ExpiresAt { get; }

    public bool IsExpired => DateTimeOffset.UtcNow >= ExpiresAt;

    public string Link => PairingQr.Build(Host, Port, Token, PcPublicKey, PcName);

    public string TokenDisplay => TrustCrypto.FormatToken(Token);

    public string HostPort => $"{Host}:{Port}";

    public string ExpiresInText
    {
        get
        {
            var remaining = ExpiresAt - DateTimeOffset.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                return "Code expired";
            }

            var seconds = (int)Math.Ceiling(remaining.TotalSeconds);
            return $"Expires in {seconds / 60}:{seconds % 60:00}";
        }
    }
}

public static class PairingQr
{
    public const string Scheme = "linkedit";

    public static string Build(
        string host,
        int port,
        string token,
        byte[] pcPublicKey,
        string pcName)
    {
        if (!TrustCrypto.TryNormalizeToken(token, out var normalizedToken))
        {
            throw new ArgumentException("Pairing token must be 32 hex characters.", nameof(token));
        }

        var key = TrustCrypto.Base64UrlEncode(pcPublicKey);
        var name = string.IsNullOrWhiteSpace(pcName) ? "Windows PC" : pcName.Trim();
        return $"{Scheme}://pair?v={ProtocolInfo.Version}" +
               $"&h={Uri.EscapeDataString(host)}" +
               $"&p={port.ToString(CultureInfo.InvariantCulture)}" +
               $"&t={normalizedToken}" +
               $"&k={key}" +
               $"&n={Uri.EscapeDataString(name)}";
    }

    public static bool TryParse(string? text, out PairingLink? link, out string error)
    {
        link = null;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(text))
        {
            error = "That pairing link is empty.";
            return false;
        }

        if (!Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri) ||
            !string.Equals(uri.Scheme, Scheme, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(uri.Host, "pair", StringComparison.OrdinalIgnoreCase))
        {
            error = "That is not a LinkedIT pairing QR code.";
            return false;
        }

        var query = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var split = part.Split('=', 2);
            var key = Uri.UnescapeDataString(split[0]);
            var value = split.Length == 2 ? Uri.UnescapeDataString(split[1]) : string.Empty;
            query[key] = value;
        }

        if (!query.TryGetValue("v", out var versionText) ||
            !int.TryParse(versionText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var version))
        {
            error = "The pairing link is missing its protocol version.";
            return false;
        }

        if (version != ProtocolInfo.Version)
        {
            error = $"Protocol mismatch: this QR is v{version}, LinkedIT speaks v{ProtocolInfo.Version}.";
            return false;
        }

        if (!query.TryGetValue("h", out var host) || string.IsNullOrWhiteSpace(host))
        {
            error = "The pairing link is missing the PC address.";
            return false;
        }

        if (!query.TryGetValue("p", out var portText) ||
            !int.TryParse(portText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var port) ||
            port is < 1 or > 65535)
        {
            error = "The pairing link has an invalid port.";
            return false;
        }

        if (!query.TryGetValue("t", out var rawToken) ||
            !TrustCrypto.TryNormalizeToken(rawToken, out var token))
        {
            error = "The pairing link has an invalid one-time code.";
            return false;
        }

        if (!query.TryGetValue("k", out var keyText) ||
            !TrustCrypto.TryBase64UrlDecode(keyText, out var keyBytes) ||
            !TrustCrypto.ValidateEcPublicKey(keyBytes))
        {
            error = "The pairing link does not contain a valid PC key.";
            return false;
        }

        var name = query.TryGetValue("n", out var rawName) && !string.IsNullOrWhiteSpace(rawName)
            ? rawName.Trim()
            : "LinkedIT PC";

        link = new PairingLink(host.Trim(), port, token, keyBytes, name, version);
        return true;
    }
}
