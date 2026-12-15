using System.Net;
using System.Net.Sockets;

namespace IIGO.Services
{
    /// <summary>
    /// The reverse proxy, if any, the panel is reached through. Requests from a trusted proxy take their client
    /// address and scheme from the proxy's headers, so sign-in limits, lockouts and the audit log see the real
    /// client rather than the proxy. Edited on the Settings page, or set in appsettings.json to override it.
    /// </summary>
    public static class TrustedProxySettings
    {
        public const string ModeSetting = "TrustedProxyMode";
        public const string AddressesSetting = "TrustedProxyAddresses";

        // Mode values. Stored in ConfigSetting, so they must not change.
        public const string ModeNone = "None";
        public const string ModeCloudflare = "Cloudflare";
        public const string ModeOther = "Other";

        public static readonly IReadOnlyList<string> Modes = [ModeNone, ModeCloudflare, ModeOther];

        /// <summary>
        /// appsettings.json section ("Mode" and "Addresses") that overrides the Settings page, for example to
        /// recover from a wrong address list. Leave it out to use the Settings page.
        /// </summary>
        public const string ConfigSection = "TrustedProxy";

        // ConfigSetting.SettingValue is varchar(300)
        public const int MaxAddressesLength = 300;

        /// <summary>
        /// Cloudflare's published ranges, from https://www.cloudflare.com/ips/ (checked December 2026).
        /// Cloudflare rarely changes them; update this list when it does.
        /// </summary>
        public static readonly IReadOnlyList<IPNetwork> CloudflareNetworks =
        [
            .. new[]
            {
                "173.245.48.0/20", "103.21.244.0/22", "103.22.200.0/22", "103.31.4.0/22", "141.101.64.0/18",
                "108.162.192.0/18", "190.93.240.0/20", "188.114.96.0/20", "197.234.240.0/22", "198.41.128.0/17",
                "162.158.0.0/15", "104.16.0.0/13", "104.24.0.0/14", "172.64.0.0/13", "131.0.72.0/22",
                "2400:cb00::/32", "2606:4700::/32", "2803:f800::/32", "2405:b500::/32", "2405:8100::/32",
                "2a06:98c0::/29", "2c0f:f248::/32"
            }.Select(IPNetwork.Parse)
        ];

        /// <summary>
        /// Reads a list of addresses and CIDR ranges separated by commas, spaces or new lines.
        /// Returns the entries that couldn't be read; the rest are in <paramref name="networks"/>.
        /// </summary>
        public static List<string> ParseAddresses(string? value, out List<IPNetwork> networks)
        {
            networks = [];
            var invalid = new List<string>();
            foreach (var entry in (value ?? "").Split([',', ';', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                if (TryParseNetwork(entry, out var network))
                {
                    if (!networks.Contains(network))
                        networks.Add(network);
                }
                else
                {
                    invalid.Add(entry);
                }
            }
            return invalid;
        }

        /// <summary>The list as it's stored: one entry per address or range, separated by ", "</summary>
        public static string Format(IEnumerable<IPNetwork> networks) => string.Join(", ", networks.Select(Format));

        private static string Format(IPNetwork network) =>
            network.PrefixLength == (network.BaseAddress.AddressFamily == AddressFamily.InterNetwork ? 32 : 128)
                ? network.BaseAddress.ToString()
                : network.ToString();

        private static bool TryParseNetwork(string entry, out IPNetwork network)
        {
            // A range with host bits set, such as 10.0.0.1/8, is read as the range it's in (10.0.0.0/8)
            if (entry.Contains('/'))
                return IPNetwork.TryParse(entry, out network);

            if (IPAddress.TryParse(entry, out var address))
            {
                address = Normalize(address);
                network = new IPNetwork(address, address.AddressFamily == AddressFamily.InterNetwork ? 32 : 128);
                return true;
            }

            network = default;
            return false;
        }

        /// <summary>Treats ::ffff:1.2.3.4 as 1.2.3.4, so it matches IPv4 ranges</summary>
        public static IPAddress Normalize(IPAddress address) =>
            address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
    }
}
