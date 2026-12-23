using System.Diagnostics.CodeAnalysis;

namespace Umbrella.Wallet.Core.Safety;

/// <summary>
/// An Electrum server as the user writes it: <c>ssl://host:50002</c>, <c>tcp://host:50001</c>, or
/// <c>ssl://host:50002/sha256:&lt;64 hex digits&gt;</c> for a server with a certificate of its own making.
///
/// Most Electrum servers people run at home sign their own certificate, which no system trusts. The
/// answer is never to skip the check: the certificate's SHA-256 is written in the address, and then
/// exactly that certificate is accepted and no other, not even one the system would trust.
/// </summary>
public sealed record ElectrumEndpoint(string Host, int Port, bool Tls, string? CertificateSha256)
{
    private const string PinPrefix = "sha256:";

    public static bool IsElectrum(Uri uri) => uri.Scheme is "ssl" or "tcp";

    /// <summary>
    /// Reads the server from an address that may go on after it: <paramref name="path"/> is what follows
    /// the host and the pin (empty for the server alone), which is where a request's own path is.
    /// </summary>
    public static bool TryParse(Uri uri, [NotNullWhen(true)] out ElectrumEndpoint? endpoint, out string path)
    {
        endpoint = null;
        path = uri.AbsolutePath.TrimEnd('/');
        if (!IsElectrum(uri) || uri.Host.Length == 0 || uri.Port <= 0) return false;

        var tls = uri.Scheme == "ssl";
        string? pin = null;
        var parts = path.TrimStart('/').Split('/', 2);
        if (parts[0].StartsWith(PinPrefix, StringComparison.OrdinalIgnoreCase))
        {
            pin = parts[0][PinPrefix.Length..].ToUpperInvariant();
            if (!tls || pin.Length != 64 || !pin.All(char.IsAsciiHexDigit)) return false;
            path = parts.Length > 1 ? "/" + parts[1] : string.Empty;
        }

        endpoint = new ElectrumEndpoint(uri.DnsSafeHost.ToLowerInvariant(), uri.Port, tls, pin);
        return true;
    }

    public override string ToString() =>
        $"{(Tls ? "ssl" : "tcp")}://{(Host.Contains(':') ? $"[{Host}]" : Host)}:{Port}{(CertificateSha256 is null ? "" : $"/{PinPrefix}{CertificateSha256}")}";
}
