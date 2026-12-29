using IIGO.Data;
using IIGO.Hosting;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using System.Security.Claims;

namespace IIGO.Components.Account
{
    // This is a server-side AuthenticationStateProvider that revalidates the security stamp for the connected user
    // every minute an interactive circuit is connected.
    internal sealed class IdentityRevalidatingAuthenticationStateProvider(
            ILoggerFactory loggerFactory,
            IServiceScopeFactory scopeFactory,
            IServiceProvider services,
            IOptions<IdentityOptions> options)
        : RevalidatingServerAuthenticationStateProvider(loggerFactory)
    {
        private readonly ILogger logger = loggerFactory.CreateLogger<IdentityRevalidatingAuthenticationStateProvider>();

        protected override TimeSpan RevalidationInterval => IigoCore.SignInValidationInterval;

        protected override async Task<bool> ValidateAuthenticationStateAsync(
            AuthenticationState authenticationState, CancellationToken cancellationToken)
        {
            // Get the user manager from a new scope to ensure it fetches fresh data
            await using var scope = scopeFactory.CreateAsyncScope();
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var valid = await ValidateSecurityStampAsync(userManager, authenticationState.User);
            if (!valid)
                ReloadPage(authenticationState.User);
            return valid;
        }

        /// <summary>
        /// Reloads the page in the browser once its user is no longer valid. A page works out what its user may do
        /// when it opens, so one left open would keep those rights. The reload goes through the sign-in cookie check,
        /// which sends the browser to the sign-in page.
        /// </summary>
        private void ReloadPage(ClaimsPrincipal user)
        {
            try
            {
                var navigation = services.GetRequiredService<NavigationManager>();
                logger.LogInformation("The sign-in of {UserName} is no longer valid, so their open page is being reloaded.", user.Identity?.Name);
                navigation.NavigateTo(navigation.Uri, forceLoad: true);
            }
            catch (Exception ex)
            {
                // No browser is attached (the page is still being rendered, or the connection has gone). The user is
                // still signed out of this page: it just isn't reloaded.
                logger.LogDebug(ex, "Could not reload the page of {UserName}", user.Identity?.Name);
            }
        }

        private async Task<bool> ValidateSecurityStampAsync(UserManager<ApplicationUser> userManager, ClaimsPrincipal principal)
        {
            var user = await userManager.GetUserAsync(principal);
            if (user is null)
            {
                return false;
            }
            else if (!userManager.SupportsUserSecurityStamp)
            {
                return true;
            }
            else
            {
                var principalStamp = principal.FindFirstValue(options.Value.ClaimsIdentity.SecurityStampClaimType);
                var userStamp = await userManager.GetSecurityStampAsync(user);
                return principalStamp == userStamp;
            }
        }
    }
}
