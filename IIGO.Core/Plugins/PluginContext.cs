namespace IIGO.Plugins
{
    /// <summary>
    /// What the panel tells a plugin about its environment. The panel itself needs no license; a plugin that does
    /// checks its own.
    /// </summary>
    public sealed class PluginContext
    {
        public required IConfiguration Configuration { get; init; }
        public required IHostEnvironment Environment { get; init; }

        /// <summary>
        /// SQLite connection string of the panel's database, with the full path resolved.
        /// A plugin with its own tables should use its own DbContext and migrations history table on this database.
        /// </summary>
        public required string ConnectionString { get; init; }

        /// <summary>
        /// The panel's data folder, which holds its database. Updates leave it alone, so a plugin's own files
        /// (a license, a cache) belong here and not next to the program.
        /// </summary>
        public required string DataDirectory { get; init; }

        /// <summary>Folder the plugin's assembly was loaded from</summary>
        public required string PluginDirectory { get; init; }
    }
}
