using IIGO.Services;
using IIGO.Services.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace IIGO.Api
{
    /// <summary>
    /// The HTTPS monitor: status, logged events, and settings, like the HTTPS Monitor page. Both editions have it.
    /// </summary>
    [Route("api/monitors/https")]
    public class HttpsMonitorController(
        ILogger<HttpsMonitorController> logger,
        CertificateMonitorService certificateMonitor,
        MonitorHistoryService historyService,
        ConfigurationService configService,
        SecretProtector secrets,
        IEnumerable<IMessengerService> messengers) : MonitorsControllerBase(logger, configService, secrets, messengers)
    {
        /// <summary>Monitor status and the issues found by the last check. CurrentIssues is null until the first check finishes.</summary>
        [HttpGet]
        public ActionResult<HttpsMonitorStatusDto> GetHttpsMonitor()
        {
            var status = Status(certificateMonitor, CertificateMonitorService.Settings);
            return new HttpsMonitorStatusDto(
                status.Enabled,
                status.IsRunning,
                status.LastRun,
                status.LastAttempt,
                status.LastError,
                certificateMonitor.LastRun == null ? null : [.. certificateMonitor.LastIssues.Select(x => new CertificateIssueDto(x.SiteName, x.Binding, x.Type.ToString(), x.Description))]);
        }

        /// <summary>Issues logged in the last <paramref name="days"/> days, newest first. Each issue is logged once per notification period.</summary>
        [HttpGet("events")]
        public async Task<ActionResult<List<CertificateEventDto>>> GetHttpsEvents([FromQuery] int days = DefaultDays)
        {
            days = Math.Clamp(days, 1, MaxDays);
            var events = await historyService.GetCertificateEventsAsync(days);
            return events.Select(x => new CertificateEventDto(Utc(x.LoggedTime), x.SiteName, x.Binding, x.IssueType, x.Description)).ToList();
        }

        [HttpGet("settings")]
        public ActionResult<MonitorSettingsDto> GetHttpsSettings() =>
            GetSettings(CertificateMonitorService.Settings, NotificationFeature.CertificateMonitor);

        [HttpPut("settings")]
        public ActionResult<MonitorSettingsDto> UpdateHttpsSettings([FromBody] UpdateMonitorSettingsRequest request) =>
            UpdateSettings("HTTPS", CertificateMonitorService.Settings, NotificationFeature.CertificateMonitor, request);

        // Times are UTC
        public record HttpsMonitorStatusDto(bool Enabled, bool IsRunning, DateTime? LastRun, DateTime? LastAttempt, string? LastError, List<CertificateIssueDto>? CurrentIssues);

        // Type is NoCertificate, NotFound, Expired, Expiring or HostMismatch
        public record CertificateIssueDto(string SiteName, string Binding, string Type, string Description);

        public record CertificateEventDto(DateTime LoggedTime, string SiteName, string Binding, string IssueType, string Description);
    }
}
