using IIGO.Api;
using IIGO.Hosting;
using IIGO.Services;
using System.Diagnostics;

namespace IIGO
{
    /// <summary>
    /// The Windows edition. The shared part of the panel is set up by <see cref="IigoCore"/>; this adds IIS,
    /// app pools, the firewall, scheduled tasks, services and Windows Update.
    /// </summary>
    public class Program
    {
        public static void Main(string[] args)
        {
            if (args.Length > 0 && args.Contains("CreateLog"))
            {
                Console.WriteLine("CreateLog argument found");
                Console.WriteLine($"Checking existence of {WindowsConstants.EventLogSource}: {EventLog.SourceExists(WindowsConstants.EventLogSource)}");
                if (EventLog.SourceExists(WindowsConstants.EventLogSource))
                {
                    var source = EventLog.LogNameFromSourceName(WindowsConstants.EventLogSource, ".");
                    Console.WriteLine($"LogNameFromSourceName: {source}");
                    if (source == "Application")
                    {
                        EventLog.DeleteEventSource(WindowsConstants.EventLogSource);
                        Console.WriteLine($"Deleted Source: {WindowsConstants.EventLogSource}");
                        EventLog.CreateEventSource(WindowsConstants.EventLogSource, WindowsConstants.EventLogName);
                        Console.WriteLine($"Created Source: {WindowsConstants.EventLogSource} on {WindowsConstants.EventLogName}");
                    }
                }
                else
                {
                    // The installer runs this before the service first starts
                    EventLog.CreateEventSource(WindowsConstants.EventLogSource, WindowsConstants.EventLogName);
                    Console.WriteLine($"Created Source: {WindowsConstants.EventLogSource} on {WindowsConstants.EventLogName}");
                }
                return;
            }

            var builder = WebApplication.CreateBuilder(args);
            builder.Logging.AddEventLog(eventLogSettings =>
            {
                eventLogSettings.SourceName = WindowsConstants.EventLogSource;
                eventLogSettings.LogName = WindowsConstants.EventLogName;
            });
            builder.Host.UseWindowsService(options =>
            {
                // Matches ServiceInstall in IIGO.Installer\Package.wxs
                options.ServiceName = "IIGOPanel";
            });

            // Sign-in, users, settings, notifications, the layout and plugins. Plugins load here and see the
            // services registered so far, not the Windows services below.
            IigoCore.AddIigoCore(builder, WindowsEdition.Options);

            // Singletons so pages can read their status, and hosted services so they run in the background
            builder.Services.AddSingleton<AppPoolMonitorService>();
            builder.Services.AddHostedService(sp => sp.GetRequiredService<AppPoolMonitorService>());
            // IIS sites and the certificate stores, for the HTTPS monitor in the core
            builder.Services.AddSingleton<IisSiteCertificates>();
            builder.Services.AddSingleton<ISiteDirectory>(sp => sp.GetRequiredService<IisSiteCertificates>());
            builder.Services.AddSingleton<ICertificateSource>(sp => sp.GetRequiredService<IisSiteCertificates>());
            builder.Services.AddSingleton<SystemMetricsService>();
            builder.Services.AddHostedService(sp => sp.GetRequiredService<SystemMetricsService>());
            builder.Services.AddSingleton<WindowsUpdateService>();
            builder.Services.AddHostedService(sp => sp.GetRequiredService<WindowsUpdateService>());
            builder.Services.AddScoped<IISService>();
            builder.Services.AddScoped<FirewallService>();
            builder.Services.AddScoped<ScheduledTaskService>();
            builder.Services.AddScoped<WindowsServiceManager>();
            // Singleton so a certificate request keeps running, and its output stays visible, after the page is closed
            builder.Services.AddSingleton<CertificateIssuanceService>();
            builder.Services.AddSingleton<IApiExceptionMapper, WindowsApiExceptionMapper>();

            var app = builder.Build();

            IigoCore.UseIigoCore(app);

            // The panel runs as LocalSystem, so its folders must only be writable by administrators
            FolderPermissionCheck.Run(app);

            app.Run();
        }
    }
}
