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
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using System.Security.Claims;
using System.Threading.RateLimiting;

namespace IIGO.Hosting
{
    /// <summary>
    /// Sets up the part of the panel every edition shares. A host calls <see cref="AddIigoCore"/>, registers its own
    /// services, builds the app, then calls <see cref="UseIigoCore"/> and runs it.
    /// </summary>
    public sealed class IigoCore
    {
        IigoCore() { }

        internal delegate IMessengerService ServiceResolver(string serviceType);

        static readonly RateLimitRejectionLog rejectionLog = new();

        /// <summary>
        /// How often a sign-in, and each open page, is checked against the user's record. A user who is deleted, or
        /// whose password or roles change, is signed out within this time.
        /// </summary>
        internal static readonly TimeSpan SignInValidationInterval = TimeSpan.FromMinutes(1);

        /// <summary>
        /// Registers the shared services and loads plugins. Plugins see these registrations, but not the host
        /// services registered after this returns.
        /// </summary>
        public static PluginRegistry AddIigoCore(WebApplicationBuilder builder, IigoHostOptions host)
        {
            ArgumentNullException.ThrowIfNull(builder);
            ArgumentNullException.ThrowIfNull(host);

            ApiScopes.UseAreas(host.ApiAreas);
            builder.Services.AddSingleton(host);

            builder.Services.AddBlazorBootstrap();

            // Add services to the container.
            builder.Services.AddRazorComponents()
                .AddInteractiveServerComponents();

            // API controllers (IIGO.Api), protected by keys from the API Keys page. Enums are written as
            // names ("Started", "Inbound"); requests may send names or numbers.
            var mvc = builder.Services.AddControllers(options => options.Filters.Add<IIGO.Api.AuditApiFilter>())
                .AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));

            // The core's own controllers (the HTTPS monitor), unless discovery already found this assembly
            var coreAssembly = typeof(IigoCore).Assembly;
            if (!mvc.PartManager.ApplicationParts.OfType<Microsoft.AspNetCore.Mvc.ApplicationParts.AssemblyPart>().Any(x => x.Assembly == coreAssembly))
                mvc.AddApplicationPart(coreAssembly);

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
            builder.Services.AddSingleton(new CoreDatabase(conn.DataSource));
            builder.Services.AddSingleton(services => new InitialPasswordFile(fullPath!, services.GetRequiredService<ILogger<InitialPasswordFile>>()));

            // Plugins add services here, and pages, menu links and permissions through the registry
            var plugins = PluginLoader.Load(builder.Services, builder.Configuration, builder.Environment, conn.ConnectionString, host.Features);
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
                // A sign-in is checked against the database once a minute rather than every 30, so a deleted user,
                // a reset password or a change of roles ends or updates it within a minute. Open pages are checked
                // just as often (IdentityRevalidatingAuthenticationStateProvider).
                options.ValidationInterval = SignInValidationInterval;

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
                    var signIn = http.Request.Path.StartsWithSegments("/Account");

                    // Only the first rejection from an address each minute is logged. Logging every one would make a
                    // flood of rejected requests cost a log line and a database write each.
                    if (!rejectionLog.ShouldLog($"{(signIn ? "account" : "api")}:{http.Connection.RemoteIpAddress}"))
                        return;

                    http.RequestServices.GetRequiredService<ILogger<IigoCore>>()
                        .LogWarning("Rate limit reached for {RemoteIp} on {Path}. Further rejections from this address in the next minute are not logged.",
                            http.Connection.RemoteIpAddress, http.Request.Path);

                    // Repeated sign-in attempts are worth seeing in the audit log; API callers over the limit are not
                    if (signIn)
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

            // Keys for cookies, tokens and stored secrets live next to the database, so they survive a change of
            // service account and aren't lost with a user profile. The host protects them at rest.
            var dataProtection = builder.Services.AddDataProtection()
                .SetApplicationName("IIGO Panel")
                .PersistKeysToFileSystem(new DirectoryInfo(fullPath!));
            host.ConfigureDataProtection?.Invoke(dataProtection);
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

            // The HTTPS monitor. The host registers ISiteDirectory and ICertificateSource for it.
            builder.Services.AddSingleton<CertificateMonitorService>();
            builder.Services.AddHostedService(sp => sp.GetRequiredService<CertificateMonitorService>());
            builder.Services.AddScoped<IMessengerService, DiscordService>();
            builder.Services.AddScoped<IMessengerService, GoogleChatService>();
            builder.Services.AddScoped<IMessengerService, PostmarkService>();
            builder.Services.AddScoped<IMessengerService, SendGridService>();
            builder.Services.AddScoped<IMessengerService, SESService>();
            builder.Services.AddScoped<IMessengerService, SlackService>();
            builder.Services.AddScoped<IMessengerService, SMTPService>();
            builder.Services.AddScoped<IMessengerService, SNSService>();

            builder.Services.AddTransient<ServiceResolver>(serviceProvider => serviceTypeName =>
            {
                var services = serviceProvider.GetServices<IMessengerService>().ToList();
                return services.First(x => x.ServiceIdentifier == serviceTypeName);
            });

            return plugins;
        }

        /// <summary>
        /// Updates the database, seeds settings, sets up the request pipeline, starts plugins and maps the endpoints.
        /// The host runs the app afterwards.
        /// </summary>
        public static void UseIigoCore(WebApplication app)
        {
            ArgumentNullException.ThrowIfNull(app);

            var plugins = app.Services.GetRequiredService<PluginRegistry>();
            var host = app.Services.GetRequiredService<IigoHostOptions>();

            if (app.Logger.IsEnabled(LogLevel.Information))
            {
                app.Logger.LogInformation(new EventId(1000), "Application Starting");
            }
            if (app.Logger.IsEnabled(LogLevel.Information))
            {
                app.Logger.LogInformation(new EventId(1001), "Database: {connDataSource}", app.Services.GetRequiredService<CoreDatabase>().DataSource);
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

            InstallInitialSettings(app, host).SafeFireAndForget();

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
                .AddAdditionalAssemblies([host.HostAssembly, .. plugins.Assemblies]);

            // Add additional endpoints required by the Identity /Account Razor components.
            app.MapAdditionalIdentityEndpoints();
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
                    context.RequestServices.GetRequiredService<ILogger<IigoCore>>()
                        .LogError(ex, "{Provider} failed to list its form-action sources", provider.GetType().FullName);
                }
            }
            return string.Join(' ', sources);
        }

        // The passwords earlier versions created these users with, and printed in the README
        const string LegacyAdminPassword = "IIGOAdmin#10";
        const string LegacyManagerPassword = "IIGOManager#10";

        /// <summary>
        /// Replaces a password that is still the one earlier versions printed in the README, since anyone can sign
        /// in with it. The new one goes in the initial passwords file and has to be changed at the next sign-in.
        /// </summary>
        private static async Task ReplaceDefaultPassword(WebApplication app, UserManager<ApplicationUser> manager, InitialPasswordFile initialPasswords, string userName, string defaultPassword)
        {
            var user = await manager.FindByNameAsync(userName);
            if (user == null || !await manager.CheckPasswordAsync(user, defaultPassword))
                return;

            // Written to the file first: a password that was set but not recorded would lock the account
            var password = InitialPasswordFile.NewPassword();
            if (!initialPasswords.TryAdd(userName, password))
                return;

            // Also ends any sign-in made with the old password
            var result = await manager.ResetPasswordAsync(user, await manager.GeneratePasswordResetTokenAsync(user), password);
            if (!result.Succeeded)
            {
                app.Logger.LogError(new EventId(2004), "Could not replace the default password of '{UserName}': {Errors}", userName, string.Join("; ", result.Errors.Select(e => e.Description)));
                return;
            }

            user.MustChangePassword = true;
            user.LockoutEnabled = true;
            await manager.UpdateAsync(user);
            app.Logger.LogWarning(new EventId(2005),
                "User '{UserName}' still had the default password from older versions, which is public. It has been replaced. The new password is in {Path} and must be changed at the next sign-in.",
                userName, initialPasswords.Path);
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

        private static async Task InstallInitialSettings(WebApplication app, IigoHostOptions host)
        {
            using (var serviceScope = app.Services.GetRequiredService<IServiceScopeFactory>().CreateScope())
            {
                using (var context = serviceScope.ServiceProvider.GetService<ApplicationDbContext>()!)
                {
                    // Settings only exist once the panel has run, so none means a brand new install
                    var isNewInstall = !context.ConfigSetting.Any();

                    host.SeedSettings?.Invoke(context, isNewInstall);

                    // HTTPS monitor defaults, for every edition
                    foreach (var setting in CertificateMonitorService.Settings)
                        if (context.ConfigSetting.Local.FirstOrDefault(x => x.SettingName == setting.Name) == null
                            && context.ConfigSetting.FirstOrDefault(x => x.SettingName == setting.Name) == null)
                            context.ConfigSetting.Add(new ConfigSetting { SettingName = setting.Name, SettingValue = setting.DefaultValue });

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

                var initialPasswords = scope.ServiceProvider.GetRequiredService<InitialPasswordFile>();

                // The default administrator only exists on a brand new database. Deleting it later is final,
                // and it has to pick its own password before the panel can be used. Its first password is random
                // and written to a file only administrators of the server can read, so nobody else can sign in first.
                // Without the file there is no user: the next start tries again.
                if (!await manager.Users.AnyAsync())
                {
                    var password = InitialPasswordFile.NewPassword();
                    if (initialPasswords.TryAdd("admin", password))
                    {
                        var user = new ApplicationUser { UserName = "admin", Email = "admin@example.com", EmailConfirmed = true, MustChangePassword = true };
                        var result = await manager.CreateAsync(user, password);
                        if (result.Succeeded)
                        {
                            await manager.AddToRoleAsync(user, "Administrator");
                            app.Logger.LogWarning(new EventId(2003), "Created the 'admin' user. Its password is in {Path} and must be changed at first sign-in.", initialPasswords.Path);
                        }
                        else
                        {
                            app.Logger.LogError(new EventId(2004), "Could not create the default 'admin' user: {Errors}", string.Join("; ", result.Errors.Select(e => e.Description)));
                        }
                    }
                }

                // Databases from earlier versions may still hold the documented default passwords
                await ReplaceDefaultPassword(app, manager, initialPasswords, "admin", LegacyAdminPassword);
                await ReplaceDefaultPassword(app, manager, initialPasswords, "manager", LegacyManagerPassword);

                // Clears out passwords that were changed while the file couldn't be updated
                await initialPasswords.PruneAsync(manager);

                // Seed default Manager role permissions
                var managerRole = await roleManager.FindByNameAsync("Manager");
                if (managerRole != null)
                {
                    using var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                    if (!dbContext.RolePermission.Any(rp => rp.RoleId == managerRole.Id))
                    {
                        foreach (var feature in host.DefaultManagerFeatures)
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

        /// <summary>Where the panel's SQLite database is, with the full path resolved</summary>
        internal sealed record CoreDatabase(string DataSource);
    }
}
