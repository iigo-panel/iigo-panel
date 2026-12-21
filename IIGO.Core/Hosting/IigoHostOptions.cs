using IIGO.Data;
using IIGO.Plugins;
using IIGO.Services;
using Microsoft.AspNetCore.DataProtection;
using System.Reflection;

namespace IIGO.Hosting
{
    /// <summary>
    /// What an edition of the panel (Windows or Linux) adds to the shared core. The host passes one of these to
    /// <see cref="IigoCore.AddIigoCore"/>, and it's registered as a singleton.
    /// </summary>
    public sealed class IigoHostOptions
    {
        /// <summary>Edition shown in the panel, such as "Windows" or "Linux"</summary>
        public required string EditionName { get; init; }

        /// <summary>The host's assembly, for the router and endpoint mapping to find its pages and API controllers</summary>
        public required Assembly HostAssembly { get; init; }

        /// <summary>The edition's permissions, from <see cref="Feature"/>. Each becomes an authorization policy.</summary>
        public required IReadOnlyList<string> Features { get; init; }

        /// <summary>Permissions the Manager role gets on a new database</summary>
        public IReadOnlyList<string> DefaultManagerFeatures { get; init; } = [];

        /// <summary>API areas a key can be given access to</summary>
        public IReadOnlyList<ApiArea> ApiAreas { get; init; } = [];

        /// <summary>
        /// The edition's sidebar links, shown before plugin links in each section. Links in the Administration section
        /// follow the panel's own.
        /// </summary>
        public IReadOnlyList<NavMenuItem> MenuItems { get; init; } = [];

        /// <summary>Extra groups on the Settings page, shown after Security</summary>
        public IReadOnlyList<SettingsSection> SettingsSections { get; init; } = [];

        /// <summary>
        /// Called after the data protection keys are set to persist next to the database. Protect them at rest here,
        /// for example with DPAPI on Windows.
        /// </summary>
        public Action<IDataProtectionBuilder>? ConfigureDataProtection { get; init; }

        /// <summary>
        /// Adds the edition's default settings at startup, before they're saved. The flag is true on a new database.
        /// Only add settings that don't exist yet.
        /// </summary>
        public Action<ApplicationDbContext, bool>? SeedSettings { get; init; }
    }

    /// <summary>
    /// A group on the Settings page: a heading and a component that receives a bool <c>ReadOnly</c> parameter,
    /// true for users who may view the settings but not change them
    /// </summary>
    public sealed record SettingsSection(string Heading, Type Component);
}
