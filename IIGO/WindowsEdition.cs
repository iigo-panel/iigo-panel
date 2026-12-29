using IIGO.Components.Shared;
using IIGO.Data;
using IIGO.Hosting;
using IIGO.Plugins;
using IIGO.Services;
using Microsoft.AspNetCore.DataProtection;

namespace IIGO
{
    /// <summary>
    /// What the Windows edition adds to the shared core: IIS, app pools, Windows Firewall, Task Scheduler,
    /// Windows services and Windows Update
    /// </summary>
    internal static class WindowsEdition
    {
        public static IigoHostOptions Options { get; } = new()
        {
            EditionName = "Windows",
            HostAssembly = typeof(Program).Assembly,
            Features = Feature.All,
            DefaultManagerFeatures =
            [
                Feature.ViewWebsites,
                Feature.ViewAppPools,
                Feature.ViewFirewallRules,
                Feature.ViewScheduledTasks,
                Feature.ViewServices,
                Feature.ViewRoles
            ],
            ApiAreas =
            [
                new(ApiScopes.Websites, "Websites", "Sites, bindings, applications, virtual directories and certificates",
                    OperateLabel: "Read, start, stop, restart & request certificates"),
                new(ApiScopes.AppPools, "App pools", "Everything also adds and deletes pools",
                    OperateLabel: "Read, start, stop & recycle"),
                new(ApiScopes.Firewall, "Firewall", "Windows Firewall rules"),
                new(ApiScopes.IPSecurity, "IP restrictions", "Server-wide IIS allow and deny rules"),
                new(ApiScopes.ScheduledTasks, "Scheduled tasks", "Everything also enables, disables and deletes tasks. Adding and changing tasks needs a full-access key",
                    OperateLabel: "Read, run & stop"),
                new(ApiScopes.Services, "Services", "The API can't add, change, stop or delete services",
                    OperateLabel: "Read, start & restart", HasWrite: false),
                new(ApiScopes.Monitors, "Monitors", "App Pool and HTTPS monitor status, events and settings"),
                new(ApiScopes.Updates, "Windows updates", "Installing is only on the Check Updates page",
                    OperateLabel: "Read & check for updates", HasWrite: false),
            ],
            MenuItems =
            [
                new(NavSections.WebServer, "Websites", "/websites", "bi bi-globe2", Policy: Feature.ViewWebsites, Order: 10),
                new(NavSections.WebServer, "App Pools", "/apppools", "bi bi-boxes", Policy: Feature.ViewAppPools, Order: 20),

                new(NavSections.System, "Status", "/status", "bi bi-activity", Policy: Feature.ViewSystemStatus, Order: 10),
                new(NavSections.System, "Processes", "/processes", "bi bi-cpu", Policy: Feature.ViewSystemStatus, Order: 20),
                new(NavSections.System, "Services", "/services", "bi bi-gear-wide-connected", Policy: Feature.ViewServices, Order: 30),
                new(NavSections.System, "Task Scheduler", "/tasks", "bi bi-calendar-check", Policy: Feature.ViewScheduledTasks, Order: 40),
                new(NavSections.System, "Firewall", "/firewall", "bi bi-shield-lock", Policy: Feature.ViewFirewallRules, Order: 50),
                new(NavSections.System, "Check updates", "/checkupdates", "bi bi-cloud-arrow-down", Roles: "Administrator", Order: 60),
            ],
            SettingsSections =
            [
                new("Certificates", typeof(CertificateIssuanceSettingsCard)),
            ],
            // Encrypted for this machine, so any account on it that can read the folder can use them
            ConfigureDataProtection = dataProtection => dataProtection.ProtectKeysWithDpapi(protectToLocalMachine: true),
            SeedSettings = SeedSettings,
        };

        static void SeedSettings(ApplicationDbContext context, bool isNewInstall)
        {
            void AddIfMissing(string name, string value)
            {
                if (context.ConfigSetting.FirstOrDefault(x => x.SettingName == name) == null)
                    context.ConfigSetting.Add(new ConfigSetting { SettingName = name, SettingValue = value });
            }

            AddIfMissing("AppPoolNotificationThreshold", "5,30");
            AddIfMissing("AppPoolNotificationEmail", "admin@example.com");
            AddIfMissing("AppPoolHistoryLength", "365");
            AddIfMissing("AppPoolMonitorEnabled", "true");
            AddIfMissing("AppPoolMonitorInterval", "2");
            AddIfMissing("AppPoolMonitorExclusions", "");
            // The core adds the HTTPS monitor's defaults

            foreach (var setting in CertificateIssuanceSettings.Settings)
                AddIfMissing(setting.Name, setting.DefaultValue);

            // The certificate warning default moved from 30 to 14 days, since Let's Encrypt clients renew
            // 30 to 21 days out. Move installs still on 30 once, then leave it so an admin can pick 30 again.
            if (context.ConfigSetting.FirstOrDefault(x => x.SettingName == "CertificateExpirationThresholdMigrated") == null)
            {
                var threshold = context.ConfigSetting.FirstOrDefault(x => x.SettingName == "CertificateExpirationThreshold");
                if (threshold?.SettingValue.Trim() == "30")
                    threshold.SettingValue = "14";

                context.ConfigSetting.Add(new ConfigSetting { SettingName = "CertificateExpirationThresholdMigrated", SettingValue = "true" });
            }
        }
    }
}
