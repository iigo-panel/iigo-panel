using Microsoft.Extensions.Primitives;
using System.Net;

namespace IIGO.Services
{
    /// <summary>
    /// The trusted proxy settings in use. Read at startup, after the Settings page saves them, and when
    /// appsettings.json changes, so a change applies without restarting the service.
    /// </summary>
    public sealed class TrustedProxyState
    {
        public sealed record Snapshot(string Mode, IReadOnlyList<IPNetwork> Networks, bool FromAppSettings)
        {
            public bool IsTrusted(IPAddress address)
            {
                address = TrustedProxySettings.Normalize(address);
                foreach (var network in Networks)
                {
                    if (network.Contains(address))
                        return true;
                }
                return false;
            }
        }

        private readonly IServiceScopeFactory scopeFactory;
        private readonly IConfiguration configuration;
        private readonly ILogger<TrustedProxyState> logger;
        private volatile Snapshot current = new(TrustedProxySettings.ModeNone, [], false);

        public TrustedProxyState(IServiceScopeFactory scopeFactory, IConfiguration configuration, ILogger<TrustedProxyState> logger)
        {
            this.scopeFactory = scopeFactory;
            this.configuration = configuration;
            this.logger = logger;
            ChangeToken.OnChange(configuration.GetReloadToken, Reload);
        }

        public Snapshot Current => current;

        public void Reload()
        {
            try
            {
                var section = configuration.GetSection(TrustedProxySettings.ConfigSection);
                var mode = section["Mode"]?.Trim();
                var addresses = section["Addresses"];
                var fromAppSettings = !string.IsNullOrEmpty(mode);

                if (!fromAppSettings)
                {
                    using var scope = scopeFactory.CreateScope();
                    var config = scope.ServiceProvider.GetRequiredService<ConfigurationService>();
                    mode = config.GetSetting(TrustedProxySettings.ModeSetting, TrustedProxySettings.ModeNone);
                    addresses = config.GetSetting(TrustedProxySettings.AddressesSetting);
                }

                current = Build(mode!, addresses, fromAppSettings);
            }
            catch (Exception ex)
            {
                // Keep the settings already in use rather than stopping the panel
                logger.LogError(new EventId(2012), ex, "Could not read the trusted proxy settings. The previous settings stay in use.");
            }
        }

        private Snapshot Build(string mode, string? addresses, bool fromAppSettings)
        {
            var source = fromAppSettings ? "appsettings.json" : "the Settings page";
            switch (mode)
            {
                case var m when m.Equals(TrustedProxySettings.ModeCloudflare, StringComparison.OrdinalIgnoreCase):
                    return new(TrustedProxySettings.ModeCloudflare, TrustedProxySettings.CloudflareNetworks, fromAppSettings);

                case var m when m.Equals(TrustedProxySettings.ModeOther, StringComparison.OrdinalIgnoreCase):
                    var invalid = TrustedProxySettings.ParseAddresses(addresses, out var networks);
                    if (invalid.Count > 0)
                        logger.LogWarning(new EventId(2013), "Trusted proxy addresses from {Source} that couldn't be read were skipped: {Invalid}",
                            source, string.Join(", ", invalid));
                    if (networks.Count == 0)
                        logger.LogWarning(new EventId(2013), "Trusted proxy mode is Other, but {Source} lists no usable addresses, so no proxy is trusted.", source);
                    return new(TrustedProxySettings.ModeOther, networks, fromAppSettings);

                case var m when m.Equals(TrustedProxySettings.ModeNone, StringComparison.OrdinalIgnoreCase):
                    return new(TrustedProxySettings.ModeNone, [], fromAppSettings);

                default:
                    logger.LogWarning(new EventId(2013), "Unknown trusted proxy mode '{Mode}' in {Source}, so no proxy is trusted. Use None, Cloudflare or Other.",
                        mode, source);
                    return new(TrustedProxySettings.ModeNone, [], fromAppSettings);
            }
        }
    }

    /// <summary>
    /// For requests from a trusted proxy, replaces the connection's address with the client's and the scheme with
    /// the one the client used. Requests from anywhere else are left alone, so their headers can't be forged.
    /// Used instead of UseForwardedHeaders, which only reads its proxy list at startup.
    /// </summary>
    public sealed class TrustedProxyMiddleware(RequestDelegate next, TrustedProxyState state, ILogger<TrustedProxyMiddleware> logger)
    {
        private const string CloudflareClientHeader = "CF-Connecting-IP";
        private const string ForwardedForHeader = "X-Forwarded-For";
        private const string ForwardedProtoHeader = "X-Forwarded-Proto";

        public Task InvokeAsync(HttpContext context)
        {
            var settings = state.Current;
            var remote = context.Connection.RemoteIpAddress;
            if (settings.Networks.Count > 0 && remote != null && settings.IsTrusted(remote))
                Apply(context, settings, remote);

            return next(context);
        }

        private void Apply(HttpContext context, TrustedProxyState.Snapshot settings, IPAddress proxy)
        {
            var request = context.Request;

            // Cloudflare puts the visitor's address in its own header, and adds it to X-Forwarded-For too
            IPAddress? client = null;
            if (settings.Mode == TrustedProxySettings.ModeCloudflare)
                client = ParseAddress(request.Headers[CloudflareClientHeader].ToString());
            client ??= ClientFromForwardedFor(request.Headers[ForwardedForHeader], settings);

            if (client != null)
            {
                context.Connection.RemoteIpAddress = client;
                context.Connection.RemotePort = 0;
            }

            // The proxy reports the scheme the client used, so a proxy that talks to the panel over plain HTTP
            // doesn't trigger the HTTPS redirect or lose the Secure sign-in cookie
            var proto = LastValue(request.Headers[ForwardedProtoHeader]);
            if (proto.Equals("https", StringComparison.OrdinalIgnoreCase))
                request.Scheme = "https";
            else if (proto.Equals("http", StringComparison.OrdinalIgnoreCase))
                request.Scheme = "http";

            if (logger.IsEnabled(LogLevel.Debug))
                logger.LogDebug("Request from trusted proxy {Proxy}: client {Client}, scheme {Scheme}", proxy, client, request.Scheme);
        }

        /// <summary>
        /// X-Forwarded-For lists the client first and each proxy after it. Walks back from the end past trusted
        /// proxies, so the first untrusted address is the client. Entries before it could be forged by the client.
        /// </summary>
        private static IPAddress? ClientFromForwardedFor(StringValues headers, TrustedProxyState.Snapshot settings)
        {
            var entries = headers
                .SelectMany(h => (h ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                .ToList();

            IPAddress? client = null;
            for (var i = entries.Count - 1; i >= 0; i--)
            {
                var address = ParseAddress(entries[i]);
                if (address == null)
                    break;

                client = address;
                if (!settings.IsTrusted(address))
                    break;
            }
            return client;
        }

        private static string LastValue(StringValues headers)
        {
            var values = headers.ToString().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return values.Length > 0 ? values[^1] : "";
        }

        /// <summary>Reads "1.2.3.4", "1.2.3.4:5678", "2001:db8::1" or "[2001:db8::1]:5678"</summary>
        private static IPAddress? ParseAddress(string? value)
        {
            value = value?.Trim();
            if (string.IsNullOrEmpty(value))
                return null;

            if (IPAddress.TryParse(value, out var address) || (IPEndPoint.TryParse(value, out var endPoint) && (address = endPoint.Address) != null))
                return TrustedProxySettings.Normalize(address);

            return null;
        }
    }
}
