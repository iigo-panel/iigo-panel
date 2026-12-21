using Microsoft.Web.Administration;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace IIGO.Services
{
    /// <summary>
    /// The HTTPS bindings of started IIS sites, and their certificates from the machine's certificate stores.
    /// </summary>
    public class IisSiteCertificates : ISiteDirectory, ICertificateSource
    {
        // Stores IIS uses for binding certificates, checked when a binding doesn't name its store
        static readonly string[] DefaultStores = ["My", "WebHosting"];

        static string ApplicationHostConfigPath =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "inetsrv", "config", "applicationHost.config");

        public Task<IReadOnlyList<HttpsBindingInfo>> GetRunningHttpsBindingsAsync(CancellationToken ct)
        {
            var started = IisStateReader.GetStates(IisStateReader.Sites, useCache: false)
                .Where(x => x.Value == "Started")
                .Select(x => x.Key)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var bindings = new List<HttpsBindingInfo>();

            // Not read-only: loading an SNI binding's certificate sets its SslFlags in memory, which throws on a
            // read-only manager. Nothing is saved because CommitChanges() is never called.
            var manager = new IisServerManager(false, ApplicationHostConfigPath);
            foreach (Site site in manager.Sites)
            {
                ct.ThrowIfCancellationRequested();

                if (!started.Contains(site.Name))
                    continue;

                foreach (Binding binding in site.Bindings)
                {
                    if (!string.Equals(binding.Protocol, "https", StringComparison.OrdinalIgnoreCase))
                        continue;

                    // Centralized certificates live in a file share, not a certificate store
                    if (binding.SslFlags.HasFlag(SslFlags.CentralCertStore))
                        continue;

                    var thumbprint = binding.CertificateHash == null || binding.CertificateHash.Length == 0
                        ? null
                        : Convert.ToHexString(binding.CertificateHash);
                    bindings.Add(new HttpsBindingInfo(site.Name, binding.BindingInformation, binding.Host, thumbprint, binding.CertificateStoreName));
                }
            }

            return Task.FromResult<IReadOnlyList<HttpsBindingInfo>>(bindings);
        }

        public CertificateLookup Find(HttpsBindingInfo binding)
        {
            if (binding.Reference == null)
                return new CertificateLookup(CertificateLookupStatus.NoCertificate);

            var cert = FindCertificate(binding.Location, binding.Reference);
            return cert == null
                ? new CertificateLookup(CertificateLookupStatus.NotFound, Description: $"Certificate {binding.Reference} was not found in the certificate store")
                : CertificateLookup.Of(cert);
        }

        static X509Certificate2? FindCertificate(string? storeName, string thumbprint)
        {
            var stores = string.IsNullOrEmpty(storeName) ? DefaultStores : [storeName, .. DefaultStores.Where(x => !x.Equals(storeName, StringComparison.OrdinalIgnoreCase))];
            foreach (var name in stores)
            {
                using var store = new X509Store(name, StoreLocation.LocalMachine);
                try
                {
                    store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
                }
                catch (CryptographicException)
                {
                    // Store doesn't exist on this server
                    continue;
                }

                var found = store.Certificates.Find(X509FindType.FindByThumbprint, thumbprint, false);
                if (found.Count > 0)
                    return found[0];
            }

            return null;
        }
    }
}
