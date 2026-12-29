using IIGO.Data;
using Microsoft.AspNetCore.Identity;
using System.Security.Cryptography;
using System.Text;

namespace IIGO.Services
{
    /// <summary>
    /// The file in the Data folder that holds passwords the panel made up itself: the first administrator's on a
    /// new install, and replacements for the default passwords older versions shipped with. A password that is
    /// printed in the README lets whoever reaches a new panel first take it over; one in a file that only
    /// administrators of the server can read does not. Each password must be changed at first sign-in, and the
    /// file is deleted once none of its passwords is still in use.
    /// </summary>
    public sealed class InitialPasswordFile
    {
        public const string FileName = "initial-passwords.txt";

        // No 0/O, 1/l/I: the password is read off a screen and typed
        const string Upper = "ABCDEFGHJKLMNPQRSTUVWXYZ";
        const string Lower = "abcdefghijkmnopqrstuvwxyz";
        const string Digits = "23456789";

        static readonly string[] Header =
        [
            "IIGO Panel made these passwords for accounts that still had a default one, or none.",
            "Sign in with the user name and password below. The panel then asks for a new password.",
            "The panel deletes this file once every password in it has been changed.",
            ""
        ];

        readonly Lock sync = new();
        readonly ILogger logger;

        internal InitialPasswordFile(string dataDirectory, ILogger logger)
        {
            Path = System.IO.Path.Combine(dataDirectory, FileName);
            this.logger = logger;
        }

        public string Path { get; }

        /// <summary>
        /// Four groups of five characters, e.g. kT7mq-Xw3Rn-p8HcD-v2NbY: about 110 bits, with the upper case,
        /// lower case, digit and symbol that the password rules ask for.
        /// </summary>
        public static string NewPassword()
        {
            while (true)
            {
                var groups = Enumerable.Range(0, 4).Select(_ => RandomNumberGenerator.GetString(Upper + Lower + Digits, 5));
                var password = string.Join('-', groups);
                if (password.Any(Upper.Contains) && password.Any(Lower.Contains) && password.Any(Digits.Contains))
                    return password;
            }
        }

        /// <summary>
        /// Records a password before it is given to <paramref name="userName"/>. Returns false, and logs why, when
        /// the file can't be written: the caller must then leave the account alone, or nobody could sign in to it.
        /// </summary>
        public bool TryAdd(string userName, string password)
        {
            lock (sync)
            {
                try
                {
                    var entries = Read();
                    entries.RemoveAll(x => string.Equals(x.UserName, userName, StringComparison.OrdinalIgnoreCase));
                    entries.Add((userName, password));
                    Write(entries);
                    return true;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    logger.LogError(new EventId(2016), ex, "Could not write {Path}, so no password was set for '{UserName}'. Check that the panel can write to its Data folder, then restart it.", Path, userName);
                    return false;
                }
            }
        }

        /// <summary>
        /// Drops passwords that are no longer in use (changed, reset, or the user is gone) and deletes the file
        /// when none are left. Call after anything that changes a password or removes a user.
        /// </summary>
        public async Task PruneAsync(UserManager<ApplicationUser> users)
        {
            if (!File.Exists(Path))
                return;

            try
            {
                List<(string UserName, string Password)> entries;
                lock (sync)
                    entries = Read();

                var inUse = new List<(string UserName, string Password)>();
                foreach (var entry in entries)
                {
                    var user = await users.FindByNameAsync(entry.UserName);
                    if (user != null && user.MustChangePassword && await users.CheckPasswordAsync(user, entry.Password))
                        inUse.Add(entry);
                }

                if (inUse.Count == entries.Count)
                    return;

                lock (sync)
                {
                    if (inUse.Count == 0)
                    {
                        File.Delete(Path);
                        logger.LogInformation("Deleted {Path}: every password in it has been changed.", Path);
                    }
                    else
                    {
                        Write(inUse);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The passwords in it no longer work, so a leftover file gives nothing away. The next start tries again.
                logger.LogWarning(ex, "Could not update {Path}.", Path);
            }
        }

        List<(string UserName, string Password)> Read()
        {
            var entries = new List<(string UserName, string Password)>();
            if (!File.Exists(Path))
                return entries;

            // Entries are "name: password". Header lines hold more than one space-separated word after the colon, or no colon.
            foreach (var line in File.ReadAllLines(Path))
            {
                var colon = line.IndexOf(": ", StringComparison.Ordinal);
                if (colon <= 0)
                    continue;
                var password = line[(colon + 2)..].Trim();
                if (password.Length > 0 && !password.Contains(' '))
                    entries.Add((line[..colon].Trim(), password));
            }
            return entries;
        }

        void Write(List<(string UserName, string Password)> entries)
        {
            var text = new StringBuilder();
            foreach (var line in Header)
                text.AppendLine(line);
            foreach (var (userName, password) in entries)
                text.AppendLine($"{userName}: {password}");

            var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
            // Windows takes the file's permissions from the Data folder, which the installer limits to SYSTEM and Administrators
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using var writer = new StreamWriter(Path, Encoding.UTF8, options);
            writer.Write(text);
        }
    }
}
