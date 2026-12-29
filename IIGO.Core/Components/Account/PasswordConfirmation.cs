using IIGO.Data;
using Microsoft.AspNetCore.Identity;

namespace IIGO.Components.Account
{
    /// <summary>
    /// The password check before a signed-in user turns off two-factor authentication, resets their authenticator
    /// or makes new recovery codes. Without it, a borrowed or stolen session could strip the second factor.
    /// </summary>
    internal static class PasswordConfirmation
    {
        public const string WrongPasswordMessage = "Error: The password is not correct.";

        /// <summary>
        /// False for users who only sign in through an external provider: they have no password to ask for
        /// </summary>
        public static Task<bool> IsNeededAsync(UserManager<ApplicationUser> users, ApplicationUser user) => users.HasPasswordAsync(user);

        public static async Task<bool> CheckAsync(UserManager<ApplicationUser> users, ApplicationUser user, string? password) =>
            !await IsNeededAsync(users, user) || (!string.IsNullOrEmpty(password) && await users.CheckPasswordAsync(user, password));
    }
}
