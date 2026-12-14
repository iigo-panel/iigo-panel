using IIGO.Services;
using Microsoft.AspNetCore.Mvc;

namespace IIGO.Api
{
    /// <summary>
    /// Requests a certificate for a site with simple-acme, like the Issue Certificate page. A request runs in the
    /// background: starting one returns its ID straight away, and the caller checks on it until it finishes.
    /// </summary>
    /// <remarks>
    /// One request runs at a time across the server. Recent requests are kept in memory, so a restart forgets them.
    /// </remarks>
    [ApiArea(ApiScopes.Websites)]
    public class CertificateRequestsController(
        ILogger<CertificateRequestsController> logger,
        IISService IISService,
        ConfigurationService configService,
        CertificateIssuanceService issuance) : ApiControllerBase(logger)
    {
        /// <summary>
        /// The host names on the site that can go on a certificate, whether requests are set up on this server,
        /// and the request running now, if any.
        /// </summary>
        [HttpGet("api/websites/{id:long}/certificate")]
        public ActionResult<CertificateOptionsDto> GetOptions(long id)
        {
            var site = IISService.GetSite(id);
            if (site == null)
                return NotFoundProblem($"Website {id} was not found");

            var settings = CertificateIssuanceSettings.Load(configService);
            var running = issuance.Current is { IsRunning: true } current ? ToDto(current, includeOutput: false) : null;
            return new CertificateOptionsDto(
                CertificateIssuanceSettings.Problem(settings),
                settings[CertificateIssuanceSettings.BaseUri].Trim() is { Length: > 0 } baseUri ? baseUri : null,
                [.. CertificateIssuanceService.GetHostOptions(site).Select(x => new HostOptionDto(x.Host, x.Reason == null, x.Reason, x.Bindings))],
                running);
        }

        /// <summary>
        /// Starts a request and returns 202 Accepted with its ID, before the certificate is issued.
        /// Check on it with GET /api/certificates/requests/{requestId} until State is no longer Running.
        /// Hosts defaults to every host name on the site that can go on a certificate, like the page.
        /// </summary>
        [HttpPost("api/websites/{id:long}/certificate")]
        [ApiAccessLevel(ApiAccess.Operate)]
        public ActionResult<CertificateRequestDto> RequestCertificate(long id, [FromBody] CertificateRequestBody? request)
        {
            request ??= new CertificateRequestBody();
            var site = IISService.GetSite(id);
            if (site == null)
                return NotFoundProblem($"Website {id} was not found");

            var options = CertificateIssuanceService.GetHostOptions(site);
            List<string> hosts;
            if (request.Hosts == null || request.Hosts.Count == 0)
            {
                hosts = [.. options.Where(x => x.Reason == null).Select(x => x.Host)];
                if (hosts.Count == 0)
                    return ConflictProblem($"None of {site.Name}'s binding host names can go on a certificate. Add a binding with a public host name first.");
            }
            else
            {
                hosts = [.. request.Hosts.Select(x => (x ?? "").Trim().ToLowerInvariant()).Where(x => x != "").Distinct()];
                var errors = hosts
                    .Select(host => (host, reason: options.FirstOrDefault(x => x.Host == host) is HostOption option
                        ? option.Reason
                        : "Not on the site's http or https bindings"))
                    .Where(x => x.reason != null)
                    .ToDictionary(x => x.host, x => new[] { x.reason! });
                if (hosts.Count == 0)
                    errors["Hosts"] = ["Give at least one host name, or leave Hosts out to use all of them."];
                if (errors.Count > 0)
                    return ValidationProblem(new ValidationProblemDetails(errors));
            }

            var commonName = (request.CommonName ?? "").Trim().ToLowerInvariant();
            if (commonName != "" && !hosts.Contains(commonName))
                return ValidationProblem(new ValidationProblemDetails(new Dictionary<string, string[]>
                {
                    ["CommonName"] = ["The common name has to be one of the host names."]
                }));

            try
            {
                // Throws InvalidOperationException when settings are missing or another request is running
                var run = issuance.Start(id, hosts, commonName == "" ? hosts[0] : commonName, request.Verbose, $"API key {KeyName}");
                var dto = ToDto(run, includeOutput: false);
                return AcceptedAtAction(nameof(GetRequest), new { requestId = run.Id }, dto);
            }
            catch (InvalidOperationException ex)
            {
                return ConflictProblem(ex.Message);
            }
            catch (Exception ex)
            {
                return Failed(ex, $"requesting a certificate for website {id}");
            }
        }

        /// <summary>Recent requests, newest first, without their output.</summary>
        [HttpGet("api/certificates/requests")]
        public ActionResult<List<CertificateRequestDto>> GetRequests() =>
            issuance.GetRecentRuns().Select(x => ToDto(x, includeOutput: false)).ToList();

        /// <summary>
        /// A request's state and simple-acme's output. Output lines are numbered from 0; pass the last response's
        /// Output.TotalLines as <paramref name="since"/> to get only lines written since then. Once State is
        /// Succeeded, Certificates lists the https bindings for the request's host names and the certificate on each.
        /// </summary>
        [HttpGet("api/certificates/requests/{requestId}")]
        public ActionResult<CertificateRequestDto> GetRequest(string requestId, [FromQuery] int since = 0)
        {
            var run = issuance.GetRun(requestId);
            return run == null
                ? NotFoundProblem($"Certificate request {requestId} was not found. Requests are forgotten when the panel restarts.")
                : ToDto(run, includeOutput: true, since);
        }

        /// <summary>
        /// Stops a running request and returns 202 Accepted. State changes to Cancelled once simple-acme has been stopped,
        /// usually within a second or two. A request that already finished gets 409.
        /// </summary>
        [HttpDelete("api/certificates/requests/{requestId}")]
        [ApiAccessLevel(ApiAccess.Operate)]
        public ActionResult<CertificateRequestDto> CancelRequest(string requestId)
        {
            var run = issuance.GetRun(requestId);
            if (run == null)
                return NotFoundProblem($"Certificate request {requestId} was not found. Requests are forgotten when the panel restarts.");
            if (!issuance.Cancel(run, $"API key {KeyName}"))
                return ConflictProblem($"Certificate request {requestId} already finished as {run.State}.");

            return Accepted(ToDto(run, includeOutput: false));
        }

        private CertificateRequestDto ToDto(IssuanceRun run, bool includeOutput, int since = 0)
        {
            CertificateOutputDto? output = null;
            if (includeOutput)
            {
                var (lines, firstLine, totalLines) = run.GetLines(Math.Max(0, since));
                output = new CertificateOutputDto(firstLine, totalLines, lines);
            }

            return new CertificateRequestDto(
                run.Id,
                run.SiteId,
                run.SiteName,
                run.Hosts,
                run.CommonName,
                run.StartedBy,
                run.StartedAt.ToUniversalTime(),
                run.FinishedAt?.ToUniversalTime(),
                run.State,
                run.ExitCode,
                Url.Action(nameof(GetRequest), new { requestId = run.Id }) ?? $"/api/certificates/requests/{run.Id}",
                includeOutput && run.State == IssuanceState.Succeeded ? InstalledCertificates(run) : null,
                output);
        }

        /// <summary>
        /// The https bindings for the request's host names as they are now, with the certificate on each
        /// </summary>
        private List<InstalledCertificateDto>? InstalledCertificates(IssuanceRun run)
        {
            try
            {
                var site = IISService.GetSites().FirstOrDefault(x => x.Id == run.SiteId);
                if (site == null)
                    return [];

                var hosts = run.Hosts.ToHashSet(StringComparer.OrdinalIgnoreCase);
                var certificates = IISService.GetCertificates();
                return [.. site.Bindings
                    .Where(x => x.Protocol == "https" && hosts.Contains(x.Host))
                    .Select(binding =>
                    {
                        var thumbprint = binding.CertificateHash is { Length: > 0 } hash ? Convert.ToHexString(hash) : null;
                        var certificate = thumbprint == null ? null
                            : certificates.FirstOrDefault(x => x.Thumbprint.Equals(thumbprint, StringComparison.OrdinalIgnoreCase));
                        return new InstalledCertificateDto(binding.Host, binding.BindingInformation, thumbprint,
                            certificate?.StoreName ?? binding.CertificateStoreName, certificate?.Name, certificate?.NotAfter.ToUniversalTime());
                    })];
            }
            catch (Exception ex)
            {
                // The request still reports Succeeded; only the binding details are missing
                Logger.LogError(ex, "Error reading the bindings of site {SiteId} after a certificate request", run.SiteId);
                return null;
            }
        }

        // Problem is why requests can't run on this server, or null when they can.
        // AcmeServer is null when simple-acme's own setting is used.
        public record CertificateOptionsDto(string? Problem, string? AcmeServer, List<HostOptionDto> Hosts, CertificateRequestDto? Running);

        // Reason is why the host name can't go on a certificate, or null when it can
        public record HostOptionDto(string Host, bool Eligible, string? Reason, IReadOnlyList<string> Bindings);

        // State is Running, Succeeded, Failed or Cancelled. Times are UTC.
        // Certificates is only set on a single request's GET once it has succeeded.
        public record CertificateRequestDto(
            string Id,
            long SiteId,
            string SiteName,
            IReadOnlyList<string> Hosts,
            string CommonName,
            string StartedBy,
            DateTime StartedAt,
            DateTime? FinishedAt,
            IssuanceState State,
            int? ExitCode,
            string StatusUrl,
            List<InstalledCertificateDto>? Certificates,
            CertificateOutputDto? Output);

        // Only the last 5,000 lines are kept, so FirstLine can be more than the since asked for
        public record CertificateOutputDto(int FirstLine, int TotalLines, IReadOnlyList<OutputLine> Lines);

        public record InstalledCertificateDto(string Host, string BindingInformation, string? Thumbprint, string? Store, string? CertificateName, DateTime? NotAfter);

        public class CertificateRequestBody
        {
            // Host names from the site's bindings. Leave out for all that can go on a certificate.
            public List<string?>? Hosts { get; set; }

            // One of Hosts; defaults to the first
            public string? CommonName { get; set; }

            // Passes --verbose to simple-acme for more detailed output
            public bool Verbose { get; set; }
        }
    }
}
