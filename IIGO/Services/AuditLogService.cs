using IIGO.Api;
using IIGO.Data;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.EntityFrameworkCore;
using System.Net;

namespace IIGO.Services
{
    /// <summary>
    /// Writes the audit log. Works out who is acting (the signed-in user or the API key) and their address,
    /// so callers only say what happened. Plugins can use it too.
    /// </summary>
    public class AuditLogService(
        IServiceScopeFactory scopeFactory,
        IHttpContextAccessor httpContextAccessor,
        AuditCircuitContext circuit,
        IServiceProvider services,
        ILogger<AuditLogService> logger)
    {
        /// <summary>How long entries are kept</summary>
        public static readonly TimeSpan Retention = TimeSpan.FromDays(365);

        /// <summary>
        /// Records an action by whoever is making the current request or using the current page.
        /// Never throws: a failure to write is logged and the action goes on.
        /// </summary>
        public async Task RecordAsync(AuditCategory category, string action, string? target = null, string? details = null, bool succeeded = true)
        {
            var (actor, actorType) = await GetActorAsync();
            await WriteAsync(category, action, actor, actorType, target, details, succeeded);
        }

        /// <summary>Records an action in the panel's pages</summary>
        public Task RecordActionAsync(string action, string? target = null, string? details = null, bool succeeded = true) =>
            RecordAsync(AuditCategory.Action, action, target, details, succeeded);

        /// <summary>Records an action in the panel's pages that failed</summary>
        public Task RecordFailedActionAsync(string action, string? target, Exception ex) =>
            RecordAsync(AuditCategory.Action, action, target, ex.Message, succeeded: false);

        /// <summary>
        /// Records a sign-in attempt. The actor is given, since nobody is signed in yet: for a failed attempt
        /// it is the user name that was typed.
        /// </summary>
        public Task RecordSignInAsync(string action, string? userName, bool succeeded, string? details = null) =>
            WriteAsync(AuditCategory.SignIn, action, string.IsNullOrWhiteSpace(userName) ? "(unknown)" : userName.Trim(),
                AuditActorType.User, target: null, details, succeeded);

        /// <summary>Records something done with an explicit actor, such as a rejected API key</summary>
        public Task RecordAsAsync(AuditCategory category, string action, string actor, AuditActorType actorType, string? target = null, string? details = null, bool succeeded = true) =>
            WriteAsync(category, action, actor, actorType, target, details, succeeded);

        /// <summary>
        /// One page of entries matching the filter, newest first, and how many match in all.
        /// Only for the audit log page, which is limited to administrators.
        /// </summary>
        public async Task<(List<AuditLogEntry> Entries, int Total)> SearchAsync(AuditLogFilter filter, int skip, int take)
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var query = db.AuditLog.AsNoTracking();

            if (filter.FromUtc != null)
                query = query.Where(x => x.Timestamp >= filter.FromUtc);
            if (filter.ToUtc != null)
                query = query.Where(x => x.Timestamp < filter.ToUtc);
            if (filter.Category != null)
                query = query.Where(x => x.Category == filter.Category);
            if (filter.Succeeded != null)
                query = query.Where(x => x.Succeeded == filter.Succeeded);
            if (!string.IsNullOrWhiteSpace(filter.Search))
            {
                // LIKE is case-insensitive in SQLite; % and _ in the search are matched literally
                const string escape = "\\";
                var pattern = "%" + filter.Search.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
                query = query.Where(x =>
                    EF.Functions.Like(x.Actor, pattern, escape) ||
                    EF.Functions.Like(x.Action, pattern, escape) ||
                    EF.Functions.Like(x.Target ?? "", pattern, escape) ||
                    EF.Functions.Like(x.Details ?? "", pattern, escape) ||
                    EF.Functions.Like(x.IpAddress ?? "", pattern, escape));
            }

            var total = await query.CountAsync();
            var entries = await query.OrderByDescending(x => x.Timestamp).ThenByDescending(x => x.Id).Skip(skip).Take(take).ToListAsync();
            return (entries, total);
        }

        private async Task<(string Actor, AuditActorType Type)> GetActorAsync()
        {
            var context = circuit.InCircuit ? null : httpContextAccessor.HttpContext;
            if (context?.Items[RequireApiKeyAttribute.KeyNameItem] is string keyName)
                return (keyName, AuditActorType.ApiKey);

            var user = context?.User;
            if (circuit.InCircuit)
            {
                try
                {
                    var state = await services.GetRequiredService<AuthenticationStateProvider>().GetAuthenticationStateAsync();
                    user = state.User;
                }
                catch (InvalidOperationException)
                {
                    // No authentication state yet
                }
            }

            var name = user?.Identity?.IsAuthenticated == true ? user.Identity.Name : null;
            return string.IsNullOrEmpty(name) ? ("(anonymous)", AuditActorType.Anonymous) : (name, AuditActorType.User);
        }

        private string? GetIpAddress()
        {
            var address = circuit.InCircuit ? circuit.RemoteIpAddress : null;
            address ??= httpContextAccessor.HttpContext?.Connection.RemoteIpAddress;
            if (address == null)
                return null;
            return (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString();
        }

        private async Task WriteAsync(AuditCategory category, string action, string actor, AuditActorType actorType, string? target, string? details, bool succeeded)
        {
            var entry = new AuditLogEntry
            {
                Timestamp = DateTime.UtcNow,
                Category = category,
                Action = Truncate(action, 100)!,
                Actor = Truncate(actor, 256)!,
                ActorType = actorType,
                IpAddress = GetIpAddress(),
                Target = Truncate(target, 500),
                Details = Truncate(details, 2000),
                Succeeded = succeeded
            };

            try
            {
                // A context of its own, so changes a page has pending in its context aren't saved with the entry,
                // and a circuit's context isn't used from two places at once
                using var scope = scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                db.AuditLog.Add(entry);
                await db.SaveChangesAsync();
            }
            catch (Exception ex)
            {
                logger.LogError(new EventId(2010), ex, "Could not write audit log entry: {Actor} {Action} {Target}", entry.Actor, entry.Action, entry.Target);
            }
        }

        private static string? Truncate(string? value, int length) =>
            value == null || value.Length <= length ? value : value[..length];
    }

    public record AuditLogFilter(DateTime? FromUtc, DateTime? ToUtc, AuditCategory? Category, bool? Succeeded, string? Search);

    /// <summary>
    /// The address of the browser using an interactive page. Pages run over a long-lived connection, where
    /// the request isn't reliably available later, so it's read once when the connection opens.
    /// </summary>
    public class AuditCircuitContext
    {
        public bool InCircuit { get; set; }
        public IPAddress? RemoteIpAddress { get; set; }
    }

    public class AuditCircuitHandler(AuditCircuitContext context, IHttpContextAccessor httpContextAccessor) : CircuitHandler
    {
        public override Task OnCircuitOpenedAsync(Circuit circuit, CancellationToken cancellationToken)
        {
            context.InCircuit = true;
            Capture();
            return Task.CompletedTask;
        }

        // A reconnect can come from a new address
        public override Task OnConnectionUpAsync(Circuit circuit, CancellationToken cancellationToken)
        {
            Capture();
            return Task.CompletedTask;
        }

        private void Capture()
        {
            var address = httpContextAccessor.HttpContext?.Connection.RemoteIpAddress;
            if (address != null)
                context.RemoteIpAddress = address;
        }
    }

    /// <summary>Deletes audit log entries older than a year, at startup and then once a day</summary>
    public class AuditLogCleanupService(IServiceScopeFactory scopeFactory, ILogger<AuditLogCleanupService> logger) : BackgroundService
    {
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            using var timer = new PeriodicTimer(TimeSpan.FromDays(1));
            do
            {
                try
                {
                    using var scope = scopeFactory.CreateScope();
                    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                    var cutoff = DateTime.UtcNow - AuditLogService.Retention;
                    var deleted = await db.AuditLog.Where(x => x.Timestamp < cutoff).ExecuteDeleteAsync(stoppingToken);
                    if (deleted > 0)
                        logger.LogInformation("Deleted {Count} audit log entries older than {Cutoff:u}", deleted, cutoff);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    logger.LogError(new EventId(2011), ex, "Could not delete old audit log entries");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
    }
}
