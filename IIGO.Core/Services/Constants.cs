using System.Reflection;

namespace IIGO.Services
{
    internal static class Constants
    {
        // The version of IIGO.Core, which holds the plugin API, so plugins are checked the same way on every edition
        public readonly static string IIGOVersion = typeof(Constants).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "1.0.0-beta";

        // The version of the edition that is running (IIGO on Windows, IIGO.Linux on Linux), shown in the footer
        public readonly static string EditionVersion = (Assembly.GetEntryAssembly() ?? typeof(Constants).Assembly).GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? IIGOVersion;
        public readonly static DateTime BuildDate = DateTime.Parse("2026/11/02");
    }
}
