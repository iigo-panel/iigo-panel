using IIGO.Data;
using IIGO.Models;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography.X509Certificates;

namespace IIGO.Services
{
    public enum CertificateIssueType { NoCertificate, NotFound, Expired, Expiring, HostMismatch }

    public record CertificateIssue(string SiteName, string Binding, CertificateIssueType Type, string Description)
    {
        public string Key => $"{SiteName}|{Binding}|{Type}";
    }

    /// <summary>
    /// Checks the certificates on HTTPS bindings of running sites for expiration, missing
    /// certificates, and certificates that don't cover the binding's host name.
    /// The edition supplies the bindings (<see cref="ISiteDirectory"/>) and the certificates (<see cref="ICertificateSource"/>).
    /// </summary>
    public class CertificateMonitorService(IServiceScopeFactory scopeFactory, ILogger<CertificateMonitorService> logger) : MonitorServiceBase(scopeFactory, logger)
    {
        // Last time each issue was included in a notification, so the same issue isn't re-sent every run
        readonly Dictionary<string, DateTime> _notified = [];

        public static readonly IReadOnlyList<MonitorSetting> Settings =
        [
            new("CertificateMonitorEnabled", "Monitoring enabled", MonitorSettingType.Toggle, "true"),
            new("CertificateMonitorInterval", "Check interval (minutes)", MonitorSettingType.Number, "10"),
            new("CertificateExpirationThreshold", "Warn before expiry (days)", MonitorSettingType.Number, "14", "Let's Encrypt clients usually renew 30 to 21 days before expiry, so a 14-day warning means renewal has likely failed."),
            new("CertificateNotificationFrequency", "Repeat notifications (hours)", MonitorSettingType.Number, "24", "How often an unresolved issue is logged and reported again."),
            new("CertificateNotificationEmail", "Notification recipients", MonitorSettingType.EmailList, "admin@example.com", "Comma-separated email addresses, used by email notification methods."),
            new("CertificateHistoryLength", "Keep history (days)", MonitorSettingType.Number, "365")
        ];

        protected override string EnabledSetting => "CertificateMonitorEnabled";
        protected override string IntervalSetting => "CertificateMonitorInterval";
        protected override int DefaultIntervalMinutes => 10;

        public IReadOnlyList<CertificateIssue> LastIssues { get; private set; } = [];

        protected override async Task RunCheckAsync(IServiceProvider services, ApplicationDbContext context, CancellationToken ct)
        {
            var thresholdDays = GetIntSetting(context, "CertificateExpirationThreshold", 14);
            var directory = services.GetRequiredService<ISiteDirectory>();
            var source = services.GetRequiredService<ICertificateSource>();
            var issues = new List<CertificateIssue>();

            foreach (var binding in await directory.GetRunningHttpsBindingsAsync(ct))
            {
                ct.ThrowIfCancellationRequested();

                using var lookup = source.Find(binding);
                issues.AddRange(CheckBinding(binding, lookup, thresholdDays, DateTime.Now));
            }

            LastIssues = issues;
            await NotifyAsync(services, context, issues, ct);
        }

        /// <summary>
        /// The issues with one binding's certificate. <paramref name="now"/> is local time, like the certificate's dates.
        /// </summary>
        public static IEnumerable<CertificateIssue> CheckBinding(HttpsBindingInfo binding, CertificateLookup lookup, int thresholdDays, DateTime now)
        {
            if (lookup.Status == CertificateLookupStatus.NoCertificate)
            {
                yield return new CertificateIssue(binding.SiteName, binding.Binding, CertificateIssueType.NoCertificate, lookup.Description ?? "No certificate is assigned to the binding");
                yield break;
            }

            var cert = lookup.Certificate;
            if (lookup.Status == CertificateLookupStatus.NotFound || cert == null)
            {
                yield return new CertificateIssue(binding.SiteName, binding.Binding, CertificateIssueType.NotFound, lookup.Description ?? "The certificate was not found");
                yield break;
            }

            var daysLeft = (cert.NotAfter - now).TotalDays;
            if (daysLeft <= 0)
                yield return new CertificateIssue(binding.SiteName, binding.Binding, CertificateIssueType.Expired, $"Certificate expired on {cert.NotAfter:d}");
            else if (daysLeft < thresholdDays)
                yield return new CertificateIssue(binding.SiteName, binding.Binding, CertificateIssueType.Expiring, $"Certificate expires in {(int)daysLeft} days ({cert.NotAfter:d})");

            var host = binding.Host;
            if (!string.IsNullOrEmpty(host) && !CoversHost(cert, host))
                yield return new CertificateIssue(binding.SiteName, binding.Binding, CertificateIssueType.HostMismatch, $"Certificate issued to {cert.GetNameInfo(X509NameType.DnsName, false)} does not cover {host}");
        }

        static bool CoversHost(X509Certificate2 cert, string host)
        {
            // Wildcard bindings ("*.example.com") need a concrete name to test against
            if (host.StartsWith("*.", StringComparison.Ordinal))
                host = "wildcard-check" + host[1..];

            try
            {
                return cert.MatchesHostname(host);
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        async Task NotifyAsync(IServiceProvider services, ApplicationDbContext context, List<CertificateIssue> issues, CancellationToken ct)
        {
            // Forget resolved issues so they notify again if they come back
            var currentKeys = issues.Select(x => x.Key).ToHashSet();
            foreach (var key in _notified.Keys.Where(x => !currentKeys.Contains(x)).ToList())
                _notified.Remove(key);

            var frequency = TimeSpan.FromHours(Math.Max(1, GetIntSetting(context, "CertificateNotificationFrequency", 24)));
            var now = DateTime.UtcNow;
            var due = issues.Where(x => !_notified.TryGetValue(x.Key, out var last) || now - last >= frequency).ToList();
            if (due.Count > 0)
            {
                // Each issue is logged and reported once per notification period, even if sending fails,
                // so a broken messenger doesn't add a log entry on every run
                foreach (var issue in due)
                {
                    _notified[issue.Key] = now;
                    context.CertificateMonitoring.Add(new CertificateMonitoring
                    {
                        SiteName = Truncate(issue.SiteName, 200),
                        Binding = Truncate(issue.Binding, 300),
                        IssueType = issue.Type.ToString(),
                        Description = Truncate(issue.Description, 500),
                        LoggedTime = now
                    });
                }
                await context.SaveChangesAsync(ct);

                var body = "The following HTTPS bindings need attention:\n\n" +
                    string.Join("\n", due.Select(x => $"{x.SiteName} ({x.Binding}): {x.Description}"));

                await SendNotificationAsync(services, context, NotificationFeature.CertificateMonitor, "CertificateNotificationEmail", "Certificate Notification", body, ct);
            }

            var cutoff = now.AddDays(-GetIntSetting(context, "CertificateHistoryLength", 365));
            await context.CertificateMonitoring.Where(x => x.LoggedTime < cutoff).ExecuteDeleteAsync(ct);
        }

        static string Truncate(string value, int length) => value.Length <= length ? value : value[..length];
    }
}
