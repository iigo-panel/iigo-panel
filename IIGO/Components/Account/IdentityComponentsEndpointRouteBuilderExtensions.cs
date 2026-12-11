using IIGO.Authentication;
using IIGO.Components.Account.Pages;
using IIGO.Components.Account.Pages.Manage;
using IIGO.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Primitives;
using System.Security.Claims;
using System.Text.Json;

namespace Microsoft.AspNetCore.Routing
{
    internal static class IdentityComponentsEndpointRouteBuilderExtensions
    {
        // These endpoints are required by the Identity Razor components defined in the /Components/Account/Pages directory of this project.
        public static IEndpointConventionBuilder MapAdditionalIdentityEndpoints(this IEndpointRouteBuilder endpoints)
        {
            ArgumentNullException.ThrowIfNull(endpoints);

            var accountGroup = endpoints.MapGroup("/Account");

            accountGroup.MapPost("/PerformExternalLogin", async Task<IResult> (
                HttpContext context,
                [FromServices] SignInManager<ApplicationUser> signInManager,
                [FromForm] string provider,
                [FromForm] string? returnUrl) =>
            {
                // Only providers offered on the sign-in page; challenging an unknown scheme throws
                var schemes = await signInManager.GetExternalAuthenticationSchemesAsync();
                if (!schemes.Any(s => s.Name == provider))
                    return TypedResults.BadRequest();

                IEnumerable<KeyValuePair<string, StringValues>> query = [
                    new("ReturnUrl", returnUrl ?? "")];

                var redirectUrl = UriHelper.BuildRelative(
                    context.Request.PathBase,
                    ExternalLogins.CallbackPath,
                    QueryString.Create(query));

                var properties = signInManager.ConfigureExternalAuthenticationProperties(provider, redirectUrl);

                // Challenging here rather than returning a result, so a provider that can't be reached (a mistyped
                // address, or its metadata failing to load) shows a message instead of the error page
                try
                {
                    await context.ChallengeAsync(provider, properties);
                    return TypedResults.Empty;
                }
                catch (Exception ex) when (!context.Response.HasStarted)
                {
                    context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(ExternalLogins))
                        .LogError(ex, "Could not start a sign-in through {Provider}", provider);
                    var display = schemes.First(s => s.Name == provider).DisplayName ?? provider;
                    var message = $"{display} sign-in could not be started. Ask an administrator to check its settings.";
                    return TypedResults.LocalRedirect($"~{ExternalLogins.CallbackPath}?RemoteError={Uri.EscapeDataString(message)}");
                }
            }).AllowAnonymous();

            accountGroup.MapPost("/Logout", async (
                ClaimsPrincipal user,
                SignInManager<ApplicationUser> signInManager,
                [FromServices] IIGO.Services.AuditLogService audit,
                [FromForm] string returnUrl) =>
            {
                if (user.Identity?.IsAuthenticated == true)
                    await audit.RecordSignInAsync("Signed out", user.Identity.Name, succeeded: true);
                await signInManager.SignOutAsync();
                return TypedResults.LocalRedirect($"~/{returnUrl}");
            }).AllowAnonymous();

            var manageGroup = accountGroup.MapGroup("/Manage").RequireAuthorization();

            var loggerFactory = endpoints.ServiceProvider.GetRequiredService<ILoggerFactory>();
            var downloadLogger = loggerFactory.CreateLogger("DownloadPersonalData");

            manageGroup.MapPost("/DownloadPersonalData", async (
                HttpContext context,
                [FromServices] UserManager<ApplicationUser> userManager,
                [FromServices] AuthenticationStateProvider authenticationStateProvider) =>
            {
                var user = await userManager.GetUserAsync(context.User);
                if (user is null)
                {
                    return Results.NotFound($"Unable to load user with ID '{userManager.GetUserId(context.User)}'.");
                }

                var userId = await userManager.GetUserIdAsync(user);
                downloadLogger.LogInformation("User with ID '{UserId}' asked for their personal data.", userId);

                // Only include personal data for download
                var personalData = new Dictionary<string, string>();
                var personalDataProps = typeof(ApplicationUser).GetProperties().Where(
                    prop => Attribute.IsDefined(prop, typeof(PersonalDataAttribute)));
                foreach (var p in personalDataProps)
                {
                    personalData.Add(p.Name, p.GetValue(user)?.ToString() ?? "null");
                }

                var logins = await userManager.GetLoginsAsync(user);
                foreach (var l in logins)
                {
                    personalData.Add($"{l.LoginProvider} external login provider key", l.ProviderKey);
                }

                personalData.Add("Authenticator Key", (await userManager.GetAuthenticatorKeyAsync(user))!);
                var fileBytes = JsonSerializer.SerializeToUtf8Bytes(personalData);

                context.Response.Headers.TryAdd("Content-Disposition", "attachment; filename=PersonalData.json");
                return TypedResults.File(fileBytes, contentType: "application/json", fileDownloadName: "PersonalData.json");
            });

            return accountGroup;
        }
    }
}
