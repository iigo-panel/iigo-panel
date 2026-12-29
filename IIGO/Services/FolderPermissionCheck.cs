using IIGO.Hosting;
using System.Security.AccessControl;
using System.Security.Principal;

namespace IIGO.Services
{
    /// <summary>
    /// Logs an error at startup when accounts other than SYSTEM and Administrators can change the panel's program
    /// files, settings or plugins, can reach its Data folder, or can read a certificate password in appsettings.json. The panel runs as LocalSystem and loads every DLL in
    /// its folder, so anyone who can write there can run code as SYSTEM, and anyone who can read the keys in Data can
    /// forge a sign-in. The installer sets these permissions; a copied or unzipped install has whatever its folder inherits.
    /// </summary>
    internal static class FolderPermissionCheck
    {
        // Rights that change a file, a folder's contents, or who may access them. The generic bits appear on
        // inherit-only entries, which Windows stores as written.
        const int GenericWrite = 0x40000000;
        const int GenericAll = 0x10000000;
        const int WriteRights = (int)(FileSystemRights.Write | FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles
            | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership) | GenericWrite | GenericAll;

        // Reading counts for the Data folder: any right but Synchronize, which grants nothing on its own
        const int AnyRights = ~(int)FileSystemRights.Synchronize;

        static readonly SecurityIdentifier TrustedInstaller = new("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464");

        public static void Run(WebApplication app)
        {
            // A developer's build folder is writable by the developer, as it should be
            if (app.Environment.IsDevelopment())
                return;

            try
            {
                var problems = new List<string>();
                var baseDirectory = AppContext.BaseDirectory;

                Check(problems, baseDirectory, isDirectory: true, WriteRights, "change");
                Check(problems, Path.Combine(baseDirectory, "appsettings.json"), isDirectory: false, WriteRights, "change");

                // A .pfx password in appsettings.json is plain text, so then reading the file matters too.
                // The configuration program limits the file and its backup when it saves one.
                var holdsPassword = app.Configuration.GetSection("Kestrel:Endpoints").GetChildren().Any(x => !string.IsNullOrEmpty(x["Certificate:Password"]))
                    || !string.IsNullOrEmpty(app.Configuration["Kestrel:Certificates:Default:Password"]);
                if (holdsPassword)
                {
                    Check(problems, Path.Combine(baseDirectory, "appsettings.json"), isDirectory: false, AnyRights, "read the certificate password in");
                    Check(problems, Path.Combine(baseDirectory, "appsettings.json.bak"), isDirectory: false, AnyRights, "read the certificate password in");
                }
                Check(problems, AppDomain.CurrentDomain.MapPath(app.Configuration["Plugins:Directory"] ?? "~/Plugins"), isDirectory: true, WriteRights, "change");

                // Plugins loaded from elsewhere, each an assembly file or a folder holding one
                foreach (var configured in app.Configuration.GetSection("Plugins:Paths").Get<string[]>() ?? [])
                {
                    var path = AppDomain.CurrentDomain.MapPath(configured);
                    Check(problems, path, isDirectory: Directory.Exists(path), WriteRights, "change");
                }

                var dataDirectory = Path.GetDirectoryName(app.Services.GetRequiredService<IigoCore.CoreDatabase>().DataSource);
                if (!string.IsNullOrEmpty(dataDirectory))
                    Check(problems, dataDirectory, isDirectory: true, AnyRights, "read or change");

                if (problems.Count > 0)
                {
                    app.Logger.LogError(new EventId(2014),
                        "Accounts other than SYSTEM and Administrators have access to the panel's files: {Problems}. " +
                        "The panel runs as LocalSystem, so an account that can change its program files, settings or plugins can take over the server, " +
                        "and one that can read the Data folder can forge a sign-in. Remove that access from each folder and everything in it.",
                        string.Join("; ", problems));
                }
            }
            catch (Exception ex)
            {
                // Never stops the panel
                app.Logger.LogWarning(new EventId(2015), ex, "Could not check the permissions on the panel's folders.");
            }
        }

        static void Check(List<string> problems, string path, bool isDirectory, int rights, string verb)
        {
            FileSystemSecurity security;
            if (isDirectory)
            {
                var directory = new DirectoryInfo(path);
                if (!directory.Exists)
                    return;
                security = directory.GetAccessControl(AccessControlSections.Access);
            }
            else
            {
                var file = new FileInfo(path);
                if (!file.Exists)
                    return;
                security = file.GetAccessControl(AccessControlSections.Access);
            }

            // Entries that only apply to what the folder holds count too: that is the panel's DLLs
            var accounts = security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>()
                .Where(rule => rule.AccessControlType == AccessControlType.Allow && ((int)rule.FileSystemRights & rights) != 0)
                .Select(rule => (SecurityIdentifier)rule.IdentityReference)
                .Where(sid => !IsTrusted(sid))
                .Distinct()
                .Select(AccountName)
                .ToList();

            if (accounts.Count > 0)
                problems.Add($"{string.Join(", ", accounts)} can {verb} {path}");
        }

        static bool IsTrusted(SecurityIdentifier sid)
        {
            if (sid.IsWellKnown(WellKnownSidType.LocalSystemSid)
                || sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid)
                // Stands for whoever creates a file there, who had to have write access already
                || sid.IsWellKnown(WellKnownSidType.CreatorOwnerSid)
                || sid.Equals(TrustedInstaller))
                return true;

            // The account the panel itself runs as, when that isn't SYSTEM
            using var identity = WindowsIdentity.GetCurrent();
            return sid.Equals(identity.User);
        }

        static string AccountName(SecurityIdentifier sid)
        {
            try
            {
                return sid.Translate(typeof(NTAccount)).Value;
            }
            catch (Exception)
            {
                // An account that no longer exists
                return sid.Value;
            }
        }
    }
}
