using System.Security.Cryptography.X509Certificates;

namespace IIGO.Services
{
    /// <summary>
    /// An HTTPS binding on a running site, as the HTTPS monitor sees it.
    /// </summary>
    /// <param name="SiteName">The site's name, as the panel shows it</param>
    /// <param name="Binding">The binding as the panel shows it, such as "*:443:example.com"</param>
    /// <param name="Host">The host name the certificate must cover, or null for a binding without one</param>
    /// <param name="Reference">
    /// Whatever the edition's <see cref="ICertificateSource"/> needs to find the certificate: a thumbprint on Windows,
    /// a file path on Linux. Null when the binding names no certificate.
    /// </param>
    /// <param name="Location">Where to look, such as a certificate store name. Optional.</param>
    public sealed record HttpsBindingInfo(string SiteName, string Binding, string? Host, string? Reference = null, string? Location = null);

    /// <summary>
    /// The edition's sites, for the HTTPS monitor. Windows reads IIS; Linux reads the sites the panel manages.
    /// </summary>
    public interface ISiteDirectory
    {
        /// <summary>
        /// HTTPS bindings of the sites that are running. Leave out bindings whose certificates the panel can't check.
        /// </summary>
        Task<IReadOnlyList<HttpsBindingInfo>> GetRunningHttpsBindingsAsync(CancellationToken ct);
    }

    public enum CertificateLookupStatus { Found, NoCertificate, NotFound }

    /// <summary>
    /// The result of looking up a binding's certificate. Disposing it disposes the certificate.
    /// </summary>
    /// <param name="Description">Overrides the HTTPS monitor's default text for NoCertificate and NotFound</param>
    public sealed record CertificateLookup(CertificateLookupStatus Status, X509Certificate2? Certificate = null, string? Description = null) : IDisposable
    {
        public static CertificateLookup Of(X509Certificate2 certificate) => new(CertificateLookupStatus.Found, certificate);

        public void Dispose() => Certificate?.Dispose();
    }

    /// <summary>
    /// Finds the certificate an HTTPS binding uses. Windows reads the certificate store; Linux reads PEM files or
    /// Caddy's storage.
    /// </summary>
    public interface ICertificateSource
    {
        CertificateLookup Find(HttpsBindingInfo binding);
    }
}
