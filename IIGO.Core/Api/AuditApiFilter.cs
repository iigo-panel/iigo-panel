using IIGO.Data;
using IIGO.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;

namespace IIGO.Api
{
    /// <summary>
    /// Records each API call made with a key that may change something (anything but GET, HEAD and OPTIONS)
    /// in the audit log, with its outcome. Registered for all controllers, so plugin APIs are covered too.
    /// Reads aren't recorded: monitoring tools poll them, and they'd crowd out the changes.
    /// </summary>
    public class AuditApiFilter(AuditLogService audit) : IAsyncActionFilter
    {
        public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
        {
            var http = context.HttpContext;
            var method = http.Request.Method;
            if (HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method))
            {
                await next();
                return;
            }

            var executed = await next();

            // Only calls that got past RequireApiKey; rejected keys are recorded there
            if (http.Items[RequireApiKeyAttribute.KeyNameItem] is not string)
                return;

            int status;
            string? problem = null;
            if (executed.Exception != null && !executed.ExceptionHandled)
            {
                status = StatusCodes.Status500InternalServerError;
                problem = "Unhandled error";
            }
            else
            {
                status = executed.Result switch
                {
                    IStatusCodeActionResult { StatusCode: int code } => code,
                    ObjectResult or JsonResult or EmptyResult or null => StatusCodes.Status200OK,
                    _ => http.Response.StatusCode
                };
                if (executed.Result is ObjectResult { Value: ProblemDetails details })
                    problem = details.Detail ?? details.Title;
            }

            var action = context.ActionDescriptor is ControllerActionDescriptor descriptor
                ? $"API {descriptor.ControllerName}.{descriptor.ActionName}"
                : $"API {method}";

            await audit.RecordAsync(AuditCategory.Api, action,
                target: $"{method} {http.Request.Path}",
                details: problem == null ? $"HTTP {status}" : $"HTTP {status}: {problem}",
                succeeded: status < 400);
        }
    }
}
