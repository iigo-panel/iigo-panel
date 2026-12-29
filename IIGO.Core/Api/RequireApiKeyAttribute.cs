using IIGO.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;

namespace IIGO.Api
{
    /// <summary>
    /// Requires a key from the API Keys page in the X-API-KEY header. Requests without an enabled,
    /// unexpired key get 401 Unauthorized before the action runs. Keys without access to the endpoint's
    /// <see cref="ApiAreaAttribute"/> area get 403 Forbidden.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
    public class RequireApiKeyAttribute : Attribute, IAsyncAuthorizationFilter
    {
        public const string HeaderName = "X-API-KEY";

        // HttpContext.Items key holding the name of the API key that made the request, for logging
        public const string KeyNameItem = "ApiKeyName";

        public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
        {
            var apiKeyService = context.HttpContext.RequestServices.GetRequiredService<ApiKeyService>();
            var providedKey = context.HttpContext.Request.Headers[HeaderName].FirstOrDefault();

            var apiKey = await apiKeyService.ValidateAsync(providedKey);
            if (apiKey != null)
            {
                context.HttpContext.Items[KeyNameItem] = apiKey.Name;

                // The most specific area wins: class attributes come before action attributes in the metadata
                // An action marked ApiFullAccess has no area, so only a full-access key gets through
                var area = context.ActionDescriptor.EndpointMetadata.OfType<ApiFullAccessAttribute>().Any()
                    ? null
                    : context.ActionDescriptor.EndpointMetadata.OfType<ApiAreaAttribute>().LastOrDefault()?.Area;
                var method = context.HttpContext.Request.Method;
                var needed = context.ActionDescriptor.EndpointMetadata.OfType<ApiAccessLevelAttribute>().LastOrDefault()?.Access
                    ?? (HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method)
                        ? ApiAccess.Read
                        : ApiAccess.Write);

                if (!ApiScopes.Allows(apiKey.Scopes, area, needed))
                {
                    var logger = context.HttpContext.RequestServices.GetRequiredService<ILogger<RequireApiKeyAttribute>>();
                    logger.LogWarning("API key {KeyName} was refused {Method} {Path}: it needs {Area} {Access} access",
                        apiKey.Name, method, context.HttpContext.Request.Path, area ?? "full", needed.ToString().ToLowerInvariant());

                    await context.HttpContext.RequestServices.GetRequiredService<AuditLogService>().RecordAsync(
                        IIGO.Data.AuditCategory.Api, "API access denied",
                        target: $"{method} {context.HttpContext.Request.Path}",
                        details: $"Key needs {area ?? "full"} {needed.ToString().ToLowerInvariant()} access", succeeded: false);

                    var detail = area == null
                        ? "This endpoint needs an API key with full access."
                        : $"This API key doesn't have {area}:{needed.ToString().ToLowerInvariant()} access.";
                    var problems = context.HttpContext.RequestServices.GetRequiredService<ProblemDetailsFactory>();
                    context.Result = new ObjectResult(problems.CreateProblemDetails(context.HttpContext, StatusCodes.Status403Forbidden, detail: detail))
                    {
                        StatusCode = StatusCodes.Status403Forbidden
                    };
                }
            }
            else
            {
                var logger = context.HttpContext.RequestServices.GetRequiredService<ILogger<RequireApiKeyAttribute>>();
                logger.LogWarning("Rejected API request to {Path} from {RemoteIp}: {Reason}",
                    context.HttpContext.Request.Path,
                    context.HttpContext.Connection.RemoteIpAddress,
                    string.IsNullOrWhiteSpace(providedKey) ? "no API key" : "invalid, disabled or expired API key");

                var reason = string.IsNullOrWhiteSpace(providedKey) ? "No API key" : "Invalid, disabled or expired API key";
                // Only the start of the key, the same prefix the API Keys page shows, so a disabled or expired key can be recognized
                var shown = string.IsNullOrWhiteSpace(providedKey) ? "(none)" : providedKey.Length > 12 ? providedKey[..12] + "..." : "(short key)";
                await context.HttpContext.RequestServices.GetRequiredService<AuditLogService>().RecordAsAsync(
                    IIGO.Data.AuditCategory.SignIn, "API key rejected", shown, IIGO.Data.AuditActorType.ApiKey,
                    target: $"{context.HttpContext.Request.Method} {context.HttpContext.Request.Path}", details: reason, succeeded: false);

                context.Result = new UnauthorizedResult();
            }
        }
    }
}
