using AsyncAwaitBestPractices;
using IIGO.Authentication;
using IIGO.Authorization;
using IIGO.Components;
using IIGO.Components.Account;
using IIGO.Data;
using IIGO.Plugins;
using IIGO.Services;
using IIGO.Services.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using System.Diagnostics;
using System.Security.Claims;
using System.Threading.RateLimiting;

namespace IIGO
{
    public class Program
    {
        internal delegate IMessengerService ServiceResolver(string serviceType);

        public static void Main(string[] args)
        {
            if (args.Length > 0 && args.Contains("CreateLog"))
            {
                Console.WriteLine("CreateLog argument found");
                Console.WriteLine($"Checking existence of {Constants.EventLogSource}: {EventLog.SourceExists(Constants.EventLogSource)}");
                if (EventLog.SourceExists(Constants.EventLogSource))
                {
                    var source = EventLog.LogNameFromSourceName(Constants.EventLogSource, ".");
                    Console.WriteLine($"LogNameFromSourceName: {source}");
                    if (source == "Application")
                    {
                        EventLog.DeleteEventSource(Constants.EventLogSource);
                        Console.WriteLine($"Deleted Source: {Constants.EventLogSource}");
                        EventLog.CreateEventSource(Constants.EventLogSource, Constants.EventLogName);
                        Console.WriteLine($"Created Source: {Constants.EventLogSource} on {Constants.EventLogName}");
                    }
                }
                else
                {
                    // The installer runs this before the service first starts
                    EventLog.CreateEventSource(Constants.EventLogSource, Constants.EventLogName);
                    Console.WriteLine($"Created Source: {Constants.EventLogSource} on {Constants.EventLogName}");
                }
                return;
            }

            var builder = WebApplication.CreateBuilder(args);
            builder.Logging.AddEventLog(eventLogSettings =>
            {
                eventLogSettings.SourceName = Constants.EventLogSource;
                eventLogSettings.LogName = Constants.EventLogName;
            });
            builder.Host.UseWindowsService(options =>
            {
                // Matches ServiceInstall in IIGO.Installer\Package.wxs
                options.ServiceName = "IIGOPanel";
            });

            builder.Services.AddBlazorBootstrap();

            // Add services to the container.
            builder.Services.AddRazorComponents()
                .AddInteractiveServerComponents();

            // API controllers (IIGO.Api), protected by keys from the API Keys page. Enums are written as
            // names ("Started", "Inbound"); requests may send names or numbers.
            var mvc = builder.Services.AddControllers(options => options.Filters.Add<IIGO.Api.AuditApiFilter>())
                .AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));

            builder.Services.AddCascadingAuthenticationState();
            builder.Services.AddScoped<IdentityUserAccessor>();
            builder.Services.AddScoped<IdentityRedirectManager>();
            builder.Services.AddScoped<AuthenticationStateProvider, IdentityRevalidatingAuthenticationStateProvider>();

            builder.Services.AddAuthentication(options =>
                {
                    options.DefaultScheme = IdentityConstants.ApplicationScheme;
                    options.DefaultSignInScheme = IdentityConstants.ExternalScheme;
                })
                .AddIdentityCookies();

            var connectionString = builder.Configuration.GetConnectionString("DefaultConnection") ?? throw new InvalidOperationException("Connection string 'DefaultConnection' not found.");
            var conn = new SqliteConnectionStringBuilder(connectionString);
            conn.DataSource = AppDomain.CurrentDomain.MapPath(conn.DataSource);
            var fullPath = Path.GetDirectoryName(conn.DataSource);
            if (!Directory.Exists(fullPath))
                Directory.CreateDirectory(fullPath!);
            builder.Services.AddDbContext<ApplicationDbContext>(options =>
                options.UseSqlite(conn.ConnectionString));

            // Plugins add services here, and pages, menu links and permissions through the registry
            var plugins = PluginLoader.Load(builder.Services, builder.Configuration, builder.Environment, conn.ConnectionString);
            builder.Services.AddSingleton(plugins);
            foreach (var assembly in plugins.Assemblies)
            {
                mvc.AddApplicationPart(assembly);
            }
#if DEBUG
            builder.Services.AddDatabaseDeveloperPageExceptionFilter();
#endif

            builder.Services.AddIdentityCore<ApplicationUser>(options =>
                {
                    options.SignIn.RequireConfirmedAccount = true;

                    // Lock accounts after repeated failed sign-ins (Login.razor passes lockoutOnFailure: true)
                    options.Lockout.AllowedForNewUsers = true;
                    options.Lockout.MaxFailedAccessAttempts = 5;
                    options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
                })
                .AddRoles<IdentityRole>()
                .AddEntityFrameworkStores<ApplicationDbContext>()
                .AddSignInManager()
                .AddClaimsPrincipalFactory<ApplicationUserClaimsPrincipalFactory>()
                .AddDefaultTokenProviders();
            builder.Services.Configure<DataProtectionTokenProviderOptions>(opt => opt.TokenLifespan = TimeSpan.FromHours(2));

            // The periodic security stamp check rebuilds the sign-in from the database, which drops the claims recording
            // how the user signed in. Keep them, so a single sign-on session still counts as one afterwards.
            builder.Services.Configure<SecurityStampValidatorOptions>(options =>
            {
                options.OnRefreshingPrincipal = context =>
                {
                    if (context.CurrentPrincipal?.Identity is not ClaimsIdentity current || context.NewPrincipal?.Identity is not ClaimsIdentity updated)
                        return Task.CompletedTask;

                    foreach (var type in new[] { ClaimTypes.AuthenticationMethod, "amr" })
                    {
                        var claim = current.FindFirst(type);
                        if (claim != null && !updated.HasClaim(c => c.Type == type))
                            updated.AddClaim(new Claim(claim.Type, claim.Value));
                    }
                    return Task.CompletedTask;
                };
            });

            // The panel is meant to be reachable from the Internet, so the sign-in cookie is only ever sent over HTTPS,
            // never with cross-site requests, and a session ends after 8 hours without activity
            builder.Services.ConfigureApplicationCookie(options =>
            {
                options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
                options.Cookie.SameSite = SameSiteMode.Strict;
                options.Cookie.HttpOnly = true;
                options.ExpireTimeSpan = TimeSpan.FromHours(8);
                options.SlidingExpiration = true;
            });

            // Per-address limits on sign-in attempts and API calls. Behind a trusted reverse proxy,
            // TrustedProxyMiddleware has already set RemoteIpAddress to the client rather than the proxy.
            builder.Services.AddRateLimiter(options =>
            {
                options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
                options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
                {
                    var address = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
                    var path = context.Request.Path;

                    if (HttpMethods.IsPost(context.Request.Method) && path.StartsWithSegments("/Account"))
                        return RateLimitPartition.GetFixedWindowLimiter($"account:{address}", _ => new FixedWindowRateLimiterOptions
                        {
                            PermitLimit = 10,
                            Window = TimeSpan.FromMinutes(1),
                            QueueLimit = 0
                        });

                    if (path.StartsWithSegments("/api"))
                        return RateLimitPartition.GetFixedWindowLimiter($"api:{address}", _ => new FixedWindowRateLimiterOptions
                        {
                            PermitLimit = 60,
                            Window = TimeSpan.FromMinutes(1),
                            QueueLimit = 0
                        });

                    return RateLimitPartition.GetNoLimiter("none");
                });
                options.OnRejected = async (context, _) =>
                {
                    var http = context.HttpContext;
                    http.RequestServices.GetRequiredService<ILogger<Program>>()
                        .LogWarning("Rate limit reached for {RemoteIp} on {Path}", http.Connection.RemoteIpAddress, http.Request.Path);

                    // Repeated sign-in attempts are worth seeing in the audit log; API callers over the limit are not
                    if (http.Request.Path.StartsWithSegments("/Account"))
                        await http.RequestServices.GetRequiredService<AuditLogService>().RecordAsAsync(
                            AuditCategory.SignIn, "Sign-in rate limit reached", "(unknown)", AuditActorType.Anonymous,
                            target: http.Request.Path, succeeded: false);
                };
            });

            builder.Services.AddAuthorization(options =>
            {
                // Anything without its own [Authorize] or [AllowAnonymous] needs a signed-in user, so a page
                // or endpoint that forgets the attribute fails closed
                options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();

                foreach (var feature in plugins.AllFeatures)
                {
                    options.AddPolicy(feature, policy =>
                    {
                        policy.RequireAuthenticatedUser();
                        policy.Requirements.Add(new FeatureRequirement(feature));
                    });
                }
            });
            builder.Services.AddSingleton<IAuthorizationHandler, FeatureAuthorizationHandler>();

            // Keys for cookies, tokens and stored secrets live next to the database, encrypted for this machine,
            // so they survive a change of service account and aren't lost with a user profile
            builder.Services.AddDataProtection()
                .SetApplicationName("IIGO Panel")
                .PersistKeysToFileSystem(new DirectoryInfo(fullPath!))
                .ProtectKeysWithDpapi(protectToLocalMachine: true);
            builder.Services.AddSingleton<SecretProtector>();
            builder.Services.AddScoped<RolePermissionService>();
            builder.Services.AddScoped<ApiKeyService>();
            builder.Services.AddScoped<UserManagementService>();

            // Audit log: who signed in or changed what, from which address. Kept for a year.
            builder.Services.AddHttpContextAccessor();
            builder.Services.AddScoped<AuditCircuitContext>();
            builder.Services.AddScoped<Microsoft.AspNetCore.Components.Server.Circuits.CircuitHandler, AuditCircuitHandler>();
            builder.Services.AddScoped<AuditLogService>();
            builder.Services.AddHostedService<AuditLogCleanupService>();

            builder.Services.AddSingleton<IEmailSender<ApplicationUser>, IdentityNoOpEmailSender>();

            builder.Services.AddScoped<ConfigurationService>();
            builder.Services.AddSingleton<TrustedProxyState>();
            builder.Services.AddScoped<MonitorHistoryService>();
            // Singletons so pages can read their status, and hosted services so they run in the background
            builder.Services.AddSingleton<AppPoolMonitorService>();
            builder.Services.AddHostedService(sp => sp.GetRequiredService<AppPoolMonitorService>());
            builder.Services.AddSingleton<CertificateMonitorService>();
            builder.Services.AddHostedService(sp => sp.GetRequiredService<CertificateMonitorService>());
            builder.Services.AddSingleton<SystemMetricsService>();
            builder.Services.AddHostedService(sp => sp.GetRequiredService<SystemMetricsService>());
            //builder.Services.AddSingleton<IISService>();
            builder.Services.AddSingleton<WindowsUpdateService>();
            builder.Services.AddHostedService(sp => sp.GetRequiredService<WindowsUpdateService>());
            builder.Services.AddScoped<IMessengerService, DiscordService>();
            builder.Services.AddScoped<IMessengerService, GoogleChatService>();
            builder.Services.AddScoped<IMessengerService, PostmarkService>();
            builder.Services.AddScoped<IMessengerService, SendGridService>();
            builder.Services.AddScoped<IMessengerService, SESService>();
            builder.Services.AddScoped<IMessengerService, SlackService>();
            builder.Services.AddScoped<IMessengerService, SMTPService>();
            builder.Services.AddScoped<IMessengerService, SNSService>();
            builder.Services.AddScoped<IISService>();
            builder.Services.AddScoped<FirewallService>();
            builder.Services.AddScoped<ScheduledTaskService>();
            builder.Services.AddScoped<WindowsServiceManager>();
            // Singleton so a certificate request keeps running, and its output stays visible, after the page is closed
            builder.Services.AddSingleton<CertificateIssuanceService>();

            builder.Services.AddTransient<ServiceResolver>(serviceProvider => serviceTypeName =>
            {
                var services = serviceProvider.GetServices<IMessengerService>().ToList();
                return services.First(x => x.ServiceIdentifier == serviceTypeName);
            });

            var app = builder.Build();

            if (app.Logger.IsEnabled(LogLevel.Information))
            {
                app.Logger.LogInformation(new EventId(1000), "Application Starting");
            }
            if (app.Logger.IsEnabled(LogLevel.Information))
            {
                app.Logger.LogInformation(new EventId(1001), "Database: {connDataSource}", conn.DataSource);
            }

            foreach (var message in plugins.Messages)
            {
                app.Logger.Log(message.Level, new EventId(message.Level >= LogLevel.Warning ? 2006 : 1003), message.Exception, "Plugins: {PluginMessage}", message.Message);
            }

            UpdateDatabase(app);

            // Before anything that reads the client address or scheme (HSTS, the HTTPS redirect, rate limits, the audit log).
            // The settings are read from the database here and again whenever they change.
            app.Services.GetRequiredService<TrustedProxyState>().Reload();
            app.UseMiddleware<TrustedProxyMiddleware>();

            // Configure the HTTP request pipeline.
            if (app.Environment.IsDevelopment())
            {
                app.UseMigrationsEndPoint();
            }
            else
            {
                app.UseExceptionHandler("/Error");
                // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
                app.UseHsts();
            }

            InstallInitialSettings(app).SafeFireAndForget();

            app.UseHttpsRedirection();

            // Browser protections for every response, including static files. The CSP lives here rather than in a
            // meta tag so frame-ancestors is honoured. Scripts come only from this site and the pinned Bootstrap and ApexCharts CDN files.
            app.Use(async (context, next) =>
            {
                var headers = context.Response.Headers;
                headers.ContentSecurityPolicy =
                    $"base-uri 'self'; object-src 'none'; frame-ancestors 'none'; form-action {FormActionSources(context)}; " +
                    "img-src 'self' data: https:; " +
                    "script-src 'self' https://cdnjs.cloudflare.com/ajax/libs/bootstrap/5.3.2/js/bootstrap.min.js https://cdnjs.cloudflare.com/ajax/libs/apexcharts/4.7.0/apexcharts.min.js; " +
                    "upgrade-insecure-requests";
                headers.XContentTypeOptions = "nosniff";
                headers.XFrameOptions = "DENY";
                headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
                headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
                await next(context);
            });

            // Static files have no version in their URLs, so make browsers check for a newer copy (a cheap 304 when
            // unchanged) instead of guessing how long theirs stays fresh and running old scripts after an update
            static void RevalidateStaticFile(Microsoft.AspNetCore.StaticFiles.StaticFileResponseContext context) =>
                context.Context.Response.Headers.CacheControl = "no-cache";

            app.UseStaticFiles(new StaticFileOptions { OnPrepareResponse = RevalidateStaticFile });
            foreach (var files in plugins.StaticFileRoots)
            {
                app.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(files.Directory), RequestPath = files.RequestPath, OnPrepareResponse = RevalidateStaticFile });
            }
            app.UseRateLimiter();
            app.UseAuthentication();
            app.UseAuthorization();
            app.UseAntiforgery();
            app.UseMiddleware<MustChangePasswordMiddleware>();
            app.UseMiddleware<RequireTwoFactorMiddleware>();

            // The sign-in cookie is marked Secure, so browsers only send it over HTTPS
            app.Lifetime.ApplicationStarted.Register(() =>
            {
                if (!app.Urls.Any(url => url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
                {
                    app.Logger.LogError(new EventId(2002),
                        "No HTTPS endpoint is configured (listening on {Urls}). Sign-in will not work over plain HTTP. " +
                        "Add a Kestrel HTTPS endpoint with a certificate in appsettings.json, or put the panel behind a reverse proxy that terminates TLS.",
                        string.Join(", ", app.Urls));
                }
            });

            // A plugin that fails here is turned off rather than stopping the panel. A plugin built against an older
            // panel typically fails this way, with MissingMethodException or TypeLoadException.
            foreach (var plugin in plugins.Plugins.ToList())
            {
                try
                {
                    plugin.Plugin.Configure(app, plugin.Context);
                }
                catch (Exception ex)
                {
                    var reason = ex is TypeInitializationException && ex.InnerException != null ? ex.InnerException : ex;
                    plugins.Disable(plugin, $"Plugin {plugin.Name} failed while starting and was turned off: {reason.Message}", ex);
                    app.Logger.LogError(new EventId(2007), ex, "Plugin {Plugin} failed while starting and was turned off. " +
                        "If the panel was updated, the plugin may need a version built for this panel.", plugin.Name);
                }
            }

            app.MapControllers();

            app.MapRazorComponents<App>()
                .AddInteractiveServerRenderMode()
                .AddAdditionalAssemblies([.. plugins.Assemblies]);

            // Add additional endpoints required by the Identity /Account Razor components.
            app.MapAdditionalIdentityEndpoints();

            app.Run();
        }

        /// <summary>
        /// 'self' plus the sign-in origins of external login providers, which the browser is redirected to after
        /// posting the sign-in form. Only plain https origins are accepted, so a provider can't inject other directives.
        /// </summary>
        private static string FormActionSources(HttpContext context)
        {
            var sources = new List<string> { "'self'" };
            foreach (var provider in context.RequestServices.GetServices<IFormActionSourceProvider>())
            {
                try
                {
                    foreach (var source in provider.GetFormActionSources())
                    {
                        if (Uri.TryCreate(source, UriKind.Absolute, out var uri)
                            && uri.Scheme == Uri.UriSchemeHttps
                            && uri.AbsolutePath == "/" && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment)
                            && string.IsNullOrEmpty(uri.UserInfo))
                        {
                            var origin = uri.GetLeftPart(UriPartial.Authority);
                            if (!sources.Contains(origin, StringComparer.OrdinalIgnoreCase))
                                sources.Add(origin);
                        }
                    }
                }
                catch (Exception ex)
                {
                    context.RequestServices.GetRequiredService<ILogger<Program>>()
                        .LogError(ex, "{Provider} failed to list its form-action sources", provider.GetType().FullName);
                }
            }
            return string.Join(' ', sources);
        }

        const string DefaultAdminPassword = "IIGOAdmin#10";

        /// <summary>
        /// Flags a user whose password is still the one from the README, so they have to change it at the next sign-in
        /// </summary>
        private static async Task RequirePasswordChangeIfDefault(WebApplication app, UserManager<ApplicationUser> manager, string userName, string defaultPassword)
        {
            var user = await manager.FindByNameAsync(userName);
            if (user == null || user.MustChangePassword || !await manager.CheckPasswordAsync(user, defaultPassword))
                return;

            user.MustChangePassword = true;
            user.LockoutEnabled = true;
            await manager.UpdateAsync(user);
            app.Logger.LogWarning(new EventId(2005), "User '{UserName}' still has the default password and must change it at the next sign-in.", userName);
        }

        private static void UpdateDatabase(WebApplication app)
        {
            using (var serviceScope = app.Services.GetRequiredService<IServiceScopeFactory>().CreateScope())
            {
                using (var context = serviceScope.ServiceProvider.GetService<ApplicationDbContext>()!)
                {
                    context.Database.Migrate();
                }
            }
        }

        private static async Task InstallInitialSettings(WebApplication app)
        {
            using (var serviceScope = app.Services.GetRequiredService<IServiceScopeFactory>().CreateScope())
            {
                using (var context = serviceScope.ServiceProvider.GetService<ApplicationDbContext>()!)
                {
                    // Settings only exist once the panel has run, so none means a brand new install
                    var isNewInstall = !context.ConfigSetting.Any();

                    if (context.ConfigSetting.FirstOrDefault(x => x.SettingName == "AppPoolNotificationThreshold") == null)
                        context.ConfigSetting.Add(new ConfigSetting { SettingName = "AppPoolNotificationThreshold", SettingValue = "5,30" });

                    if (context.ConfigSetting.FirstOrDefault(x => x.SettingName == "AppPoolNotificationEmail") == null)
                        context.ConfigSetting.Add(new ConfigSetting { SettingName = "AppPoolNotificationEmail", SettingValue = "admin@example.com" });

                    if (context.ConfigSetting.FirstOrDefault(x => x.SettingName == "AppPoolHistoryLength") == null)
                        context.ConfigSetting.Add(new ConfigSetting { SettingName = "AppPoolHistoryLength", SettingValue = "365" });

                    if (context.ConfigSetting.FirstOrDefault(x => x.SettingName == "AppPoolMonitorEnabled") == null)
                        context.ConfigSetting.Add(new ConfigSetting { SettingName = "AppPoolMonitorEnabled", SettingValue = "true" });

                    if (context.ConfigSetting.FirstOrDefault(x => x.SettingName == "AppPoolMonitorInterval") == null)
                        context.ConfigSetting.Add(new ConfigSetting { SettingName = "AppPoolMonitorInterval", SettingValue = "2" });

                    if (context.ConfigSetting.FirstOrDefault(x => x.SettingName == "AppPoolMonitorExclusions") == null)
                        context.ConfigSetting.Add(new ConfigSetting { SettingName = "AppPoolMonitorExclusions", SettingValue = "" });

                    if (context.ConfigSetting.FirstOrDefault(x => x.SettingName == "CertificateMonitorEnabled") == null)
                        context.ConfigSetting.Add(new ConfigSetting { SettingName = "CertificateMonitorEnabled", SettingValue = "true" });

                    if (context.ConfigSetting.FirstOrDefault(x => x.SettingName == "CertificateMonitorInterval") == null)
                        context.ConfigSetting.Add(new ConfigSetting { SettingName = "CertificateMonitorInterval", SettingValue = "10" });

                    if (context.ConfigSetting.FirstOrDefault(x => x.SettingName == "CertificateExpirationThreshold") == null)
                        context.ConfigSetting.Add(new ConfigSetting { SettingName = "CertificateExpirationThreshold", SettingValue = "14" });

                    if (context.ConfigSetting.FirstOrDefault(x => x.SettingName == "CertificateNotificationFrequency") == null)
                        context.ConfigSetting.Add(new ConfigSetting { SettingName = "CertificateNotificationFrequency", SettingValue = "24" });

                    if (context.ConfigSetting.FirstOrDefault(x => x.SettingName == "CertificateNotificationEmail") == null)
                        context.ConfigSetting.Add(new ConfigSetting { SettingName = "CertificateNotificationEmail", SettingValue = "admin@example.com" });

                    if (context.ConfigSetting.FirstOrDefault(x => x.SettingName == "CertificateHistoryLength") == null)
                        context.ConfigSetting.Add(new ConfigSetting { SettingName = "CertificateHistoryLength", SettingValue = "365" });

                    foreach (var setting in CertificateIssuanceSettings.Settings)
                    {
                        if (context.ConfigSetting.FirstOrDefault(x => x.SettingName == setting.Name) == null)
                            context.ConfigSetting.Add(new ConfigSetting { SettingName = setting.Name, SettingValue = setting.DefaultValue });
                    }

                    // The certificate warning default moved from 30 to 14 days, since Let's Encrypt clients renew
                    // 30 to 21 days out. Move installs still on 30 once, then leave it so an admin can pick 30 again.
                    if (context.ConfigSetting.FirstOrDefault(x => x.SettingName == "CertificateExpirationThresholdMigrated") == null)
                    {
                        var threshold = context.ConfigSetting.FirstOrDefault(x => x.SettingName == "CertificateExpirationThreshold");
                        if (threshold?.SettingValue.Trim() == "30")
                            threshold.SettingValue = "14";

                        context.ConfigSetting.Add(new ConfigSetting { SettingName = "CertificateExpirationThresholdMigrated", SettingValue = "true" });
                    }

                    // New installs expect Cloudflare in front. Existing installs keep reading the connection's
                    // address until an administrator picks a proxy, so an update doesn't change whom the panel trusts.
                    if (context.ConfigSetting.FirstOrDefault(x => x.SettingName == TrustedProxySettings.ModeSetting) == null)
                        context.ConfigSetting.Add(new ConfigSetting
                        {
                            SettingName = TrustedProxySettings.ModeSetting,
                            SettingValue = isNewInstall ? TrustedProxySettings.ModeCloudflare : TrustedProxySettings.ModeNone
                        });

                    if (context.ConfigSetting.FirstOrDefault(x => x.SettingName == TrustedProxySettings.AddressesSetting) == null)
                        context.ConfigSetting.Add(new ConfigSetting { SettingName = TrustedProxySettings.AddressesSetting, SettingValue = "" });

                    context.SaveChanges();
                }
            }
            app.Services.GetRequiredService<TrustedProxyState>().Reload();

            using (var scope = app.Services.GetRequiredService<IServiceScopeFactory>().CreateScope())
            {
                var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();

                if (await roleManager.FindByNameAsync("Administrator") == null)
                {
                    var result = await roleManager.CreateAsync(new IdentityRole { Name = "Administrator" });
                }

                if (await roleManager.FindByNameAsync("Manager") == null)
                {
                    var result = await roleManager.CreateAsync(new IdentityRole { Name = "Manager" });
                }

                // The default administrator only exists on a brand new database. Deleting it later is final,
                // and it has to pick its own password before the panel can be used.
                if (!await manager.Users.AnyAsync())
                {
                    var user = new ApplicationUser { UserName = "admin", Email = "admin@example.com", EmailConfirmed = true, MustChangePassword = true };
                    var result = await manager.CreateAsync(user, DefaultAdminPassword);
                    if (result.Succeeded)
                    {
                        await manager.AddToRoleAsync(user, "Administrator");
                        app.Logger.LogWarning(new EventId(2003), "Created the default 'admin' user. The password must be changed at first sign-in.");
                    }
                    else
                    {
                        app.Logger.LogError(new EventId(2004), "Could not create the default 'admin' user: {Errors}", string.Join("; ", result.Errors.Select(e => e.Description)));
                    }
                }

                // Databases from earlier versions may still hold the documented default passwords
                await RequirePasswordChangeIfDefault(app, manager, "admin", DefaultAdminPassword);
                await RequirePasswordChangeIfDefault(app, manager, "manager", "IIGOManager#10");

                // Seed default Manager role permissions
                var managerRole = await roleManager.FindByNameAsync("Manager");
                if (managerRole != null)
                {
                    using var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                    if (!dbContext.RolePermission.Any(rp => rp.RoleId == managerRole.Id))
                    {
                        var defaultManagerFeatures = new[]
                        {
                            Feature.ViewWebsites,
                            Feature.ViewAppPools,
                            Feature.ViewFirewallRules,
                            Feature.ViewScheduledTasks,
                            Feature.ViewServices,
                            Feature.ViewRoles
                        };
                        foreach (var feature in defaultManagerFeatures)
                        {
                            dbContext.RolePermission.Add(new RolePermission { RoleId = managerRole.Id, Feature = feature });
                        }
                        await dbContext.SaveChangesAsync();
                    }
                }
            }

            using (var scope = app.Services.GetRequiredService<IServiceScopeFactory>().CreateScope())
            {
                var services = scope.ServiceProvider.GetServices<IMessengerService>().ToList();
                foreach (var service in services)
                {
                    service.Initialize();
                }

                // Monitors used to pick email services one by one. Move them to "Email", which sends through
                // the service chosen on the Settings page, starting with the one they already used.
                var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var emailServices = services.Where(x => x.IsEmail).Select(x => x.ServiceIdentifier).ToList();
                var oldSubscriptions = context.NotificationSubscription.Where(x => emailServices.Contains(x.ServiceIdentifier)).ToList();
                if (!context.ConfigSetting.Any(x => x.SettingName == EmailNotifications.Setting))
                    context.ConfigSetting.Add(new ConfigSetting { SettingName = EmailNotifications.Setting, SettingValue = oldSubscriptions.FirstOrDefault()?.ServiceIdentifier ?? EmailNotifications.DefaultService });
                foreach (var feature in oldSubscriptions.Select(x => x.Feature).Distinct())
                {
                    if (!context.NotificationSubscription.Any(x => x.Feature == feature && x.ServiceIdentifier == EmailNotifications.ServiceIdentifier))
                        context.NotificationSubscription.Add(new NotificationSubscription { Feature = feature, ServiceIdentifier = EmailNotifications.ServiceIdentifier });
                }
                context.NotificationSubscription.RemoveRange(oldSubscriptions);
                context.SaveChanges();
            }
        }
    }
}
