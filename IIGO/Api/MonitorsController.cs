using IIGO.Services;
using IIGO.Services.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace IIGO.Api
{
    /// <summary>
    /// The App Pool monitor: status, logged events, and settings, like the App Pool Monitor page.
    /// The HTTPS monitor's routes are in the core (HttpsMonitorController).
    /// </summary>
    [Route("api/monitors/apppool")]
    public class MonitorsController(
        ILogger<MonitorsController> logger,
        AppPoolMonitorService appPoolMonitor,
        MonitorHistoryService historyService,
        ConfigurationService configService,
        SecretProtector secrets,
        IEnumerable<IMessengerService> messengers) : MonitorsControllerBase(logger, configService, secrets, messengers)
    {
        [HttpGet]
        public ActionResult<MonitorStatusDto> GetAppPoolMonitor() => Status(appPoolMonitor, AppPoolMonitorService.Settings);

        /// <summary>Pools the monitor started in the last <paramref name="days"/> days, newest first, with a count per pool.</summary>
        [HttpGet("events")]
        public async Task<ActionResult<AppPoolEventsDto>> GetAppPoolEvents([FromQuery] int days = DefaultDays)
        {
            days = Math.Clamp(days, 1, MaxDays);
            var events = await historyService.GetAppPoolEventsAsync(days);
            return new AppPoolEventsDto(
                days,
                [.. events.GroupBy(x => x.AppPoolName)
                    .OrderByDescending(x => x.Count())
                    .Select(x => new AppPoolRestartSummary(x.Key, x.Count(), Utc(x.Max(e => e.AppPoolStartTime))))],
                [.. events.Select(x => new AppPoolEvent(x.AppPoolName, Utc(x.AppPoolStartTime)))]);
        }

        [HttpGet("settings")]
        public ActionResult<MonitorSettingsDto> GetAppPoolSettings() =>
            GetSettings(AppPoolMonitorService.Settings, NotificationFeature.AppPoolMonitor);

        [HttpPut("settings")]
        public ActionResult<MonitorSettingsDto> UpdateAppPoolSettings([FromBody] UpdateMonitorSettingsRequest request) =>
            UpdateSettings("App Pool", AppPoolMonitorService.Settings, NotificationFeature.AppPoolMonitor, request);

        public record AppPoolEventsDto(int Days, List<AppPoolRestartSummary> Summary, List<AppPoolEvent> Events);

        public record AppPoolRestartSummary(string AppPoolName, int Restarts, DateTime LastRestart);

        public record AppPoolEvent(string AppPoolName, DateTime StartTime);
    }
}
