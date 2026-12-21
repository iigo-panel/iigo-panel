using IISManager;
using IIGO.Services;

namespace IIGO.Api
{
    /// <summary>
    /// API responses for exceptions from IIS and Task Scheduler
    /// </summary>
    internal sealed class WindowsApiExceptionMapper : IApiExceptionMapper
    {
        public (int StatusCode, bool Log)? Map(Exception exception) => exception switch
        {
            AppPoolNotFoundException => (StatusCodes.Status404NotFound, false),
            // The panel's account can't change scheduled tasks; the message names the account
            TaskSchedulerAccessException => (StatusCodes.Status500InternalServerError, true),
            _ => null
        };
    }
}
