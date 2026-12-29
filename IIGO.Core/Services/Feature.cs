namespace IIGO.Services
{
    public static class Feature
    {
        public const string ViewWebsites = "ViewWebsites";
        public const string EditWebsites = "EditWebsites";
        public const string CreateWebsites = "CreateWebsites";
        public const string ViewAppPools = "ViewAppPools";
        public const string EditAppPools = "EditAppPools";
        public const string CreateAppPools = "CreateAppPools";
        // Linux edition: site backends (systemd services and PHP-FPM pools), which take the place of app pools
        public const string ViewBackends = "ViewBackends";
        public const string EditBackends = "EditBackends";
        public const string CreateBackends = "CreateBackends";
        public const string ViewFirewallRules = "ViewFirewallRules";
        public const string EditFirewallRules = "EditFirewallRules";
        public const string ViewScheduledTasks = "ViewScheduledTasks";
        // Running, ending, enabling, disabling and deleting only; adding and changing tasks is limited to the
        // Administrator role, since a task can run any program as SYSTEM
        public const string EditScheduledTasks = "EditScheduledTasks";
        public const string ViewServices = "ViewServices";
        // Starting and restarting only; adding, editing, deleting and stopping services is limited to the Administrator role
        public const string StartRestartServices = "StartRestartServices";
        public const string ViewSettings = "ViewSettings";
        // Viewing only; creating roles and changing their permissions is limited to the Administrator role,
        // since anyone who can change permissions can grant themselves everything
        public const string ViewRoles = "ViewRoles";
        // Viewing only; creating, disabling and deleting keys is limited to the Administrator role
        public const string ViewApiKeys = "ViewApiKeys";
        // System status and the process list, which shows every process's command line
        public const string ViewSystemStatus = "ViewSystemStatus";

        /// <summary>
        /// The features of the Windows edition, kept for plugins built before editions existed. Each edition passes
        /// its own list to the panel (IigoHostOptions.Features); the panel's policies come from that list, not this one.
        /// </summary>
        public static readonly IReadOnlyList<string> All =
        [
            ViewWebsites, EditWebsites, CreateWebsites,
            ViewAppPools, EditAppPools, CreateAppPools,
            ViewFirewallRules, EditFirewallRules,
            ViewScheduledTasks, EditScheduledTasks,
            ViewServices, StartRestartServices,
            ViewSettings,
            ViewRoles,
            ViewApiKeys,
            ViewSystemStatus
        ];
    }
}
