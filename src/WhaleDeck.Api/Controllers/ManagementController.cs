using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WhaleDeck.Api.Security;
using WhaleDeck.Application.Abstractions;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Api.Controllers;

[ApiController]
[Authorize(Policy = "Administrator")]
[Route("api/v1")]
public sealed class ManagementController(
    IAgentGateway agent,
    IManagementQuery queries,
    ICatalogProvider catalog,
    IIdentityDirectory identity,
    OperationService operations,
    ApplicationService applications,
    ApplicationConfigurationService applicationConfiguration,
    ContainerUpdateService containerUpdates,
    ContainerDiagnosticService containerDiagnostics,
    DockerEventService dockerEvents) : ControllerBase
{
    [HttpGet("containers")]
    [ProducesResponseType<IReadOnlyCollection<ContainerDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Containers([FromQuery] bool includeStopped = true, CancellationToken cancellationToken = default) =>
        Ok(await agent.ListContainersAsync(includeStopped, cancellationToken));

    [HttpGet("containers/{containerId}/logs")]
    public async Task<IActionResult> ContainerLogs(
        string containerId,
        [FromQuery] int tail = 300,
        [FromQuery] int sinceMinutes = 60,
        CancellationToken cancellationToken = default) =>
        Ok(await agent.GetContainerLogsAsync(containerId, tail, sinceMinutes, cancellationToken));

    [HttpGet("containers/{containerId}/stats")]
    public async Task<IActionResult> ContainerStats(string containerId, CancellationToken cancellationToken = default) =>
        Ok(await agent.GetContainerStatsAsync(containerId, cancellationToken));

    /// <summary>Reads the bounded Agent container usage cache; reading does not trigger Docker sampling.</summary>
    [HttpGet("containers/usage")]
    public async Task<IActionResult> ContainerUsage(CancellationToken cancellationToken) =>
        Ok(await agent.GetContainerUsageAsync(cancellationToken));

    [HttpGet("containers/{containerId}/inspect")]
    [ProducesResponseType<ContainerInspectDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ContainerInspect(string containerId, CancellationToken cancellationToken = default) =>
        Ok(await agent.InspectContainerAsync(containerId, cancellationToken));

    /// <summary>Exports a bounded, redacted diagnostic bundle for one container.</summary>
    [HttpGet("containers/{containerId}/diagnostics")]
    public async Task<IActionResult> ContainerDiagnostics(string containerId, CancellationToken cancellationToken = default)
    {
        var bundle = await containerDiagnostics.CreateAsync(containerId, cancellationToken);
        return File(bundle.Content, "application/zip", bundle.FileName);
    }

    [HttpGet("containers/update-history")]
    public async Task<IActionResult> ContainerUpdateHistory(
        [FromQuery] string? containerId,
        [FromQuery] int take = 100,
        CancellationToken cancellationToken = default) =>
        Ok(await containerUpdates.ListAsync(containerId, take, cancellationToken));

    [HttpGet("containers/events")]
    public async Task<IActionResult> ContainerEvents(
        [FromQuery] string? containerId,
        [FromQuery] int take = 100,
        CancellationToken cancellationToken = default) =>
        Ok(await dockerEvents.ListAsync(containerId, take, cancellationToken));

    [HttpGet("applications/popular")]
    public async Task<IActionResult> Popular(CancellationToken cancellationToken) => Ok(await catalog.GetPopularAsync(cancellationToken));

    [HttpGet("applications/catalog-tags")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> CatalogTags([FromServices] ICatalogVersions versions,
        [FromQuery] string id, [FromQuery] string repository, [FromQuery] string source,
        [FromQuery] int page, [FromQuery] string? filter, CancellationToken cancellationToken)
    {
        var result = await versions.ListAsync(id, repository, source, page, filter, cancellationToken);
        return result switch
        {
            null => NotFound(),
            { Status: "invalid" } => BadRequest(),
            _ => Ok(result)
        };
    }

    [HttpGet("applications/installations")]
    public async Task<IActionResult> ApplicationInstallations(CancellationToken cancellationToken) =>
        Ok(await applications.ListAsync(cancellationToken));

    [HttpGet("applications/installations/{id:guid}")]
    public async Task<IActionResult> Application(Guid id, CancellationToken cancellationToken)
    {
        var application = await applications.FindAsync(id, cancellationToken);
        return application is null ? NotFound() : Ok(application);
    }

    /// <summary>Returns registered application parameters and environment names, never secret values or existing commands.</summary>
    [HttpGet("applications/configuration")]
    [ProducesResponseType<ApplicationConfigurationDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ApplicationConfiguration([FromQuery] string resourceId, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await applicationConfiguration.ReadAsync(resourceId, cancellationToken));
    }

    [HttpPost("applications/configuration/plan")]
    public async Task<IActionResult> ApplicationConfigurationPlan([FromBody] ApplicationConfigurationPlanRequest request, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await applicationConfiguration.PlanAsync(User.RequireSubject(), request.ResourceId, request.ExpectedFingerprint,
            request.InputTicket, cancellationToken));
    }

    [HttpGet("users")]
    public async Task<IActionResult> Users(CancellationToken cancellationToken) => Ok(await identity.ListUsersAsync(cancellationToken));

    [HttpGet("groups")]
    public async Task<IActionResult> Groups(CancellationToken cancellationToken) => Ok(await identity.ListGroupsAsync(cancellationToken));

    [HttpGet("sso")]
    public async Task<IActionResult> Sso(CancellationToken cancellationToken) => Ok(await identity.ListSsoApplicationsAsync(cancellationToken));

    [HttpGet("config-repository/status")]
    public async Task<IActionResult> ConfigRepositoryStatus(CancellationToken cancellationToken) =>
        Ok(await agent.GetConfigRepositoryStatusAsync(cancellationToken));

    [HttpGet("docker/settings")]
    public async Task<IActionResult> DockerSettings(CancellationToken cancellationToken) =>
        Ok(await agent.GetDockerSettingsAsync(cancellationToken));

    public sealed record ImageUpdateRequest(string ResourceId, string Reference);

    [HttpGet("images/build-cache")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> BuildCache(CancellationToken cancellationToken) =>
        Ok(await agent.ListResourcesAsync("build-cache-usage", cancellationToken));

    [HttpGet("images/builds")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> ImageBuilds(CancellationToken cancellationToken) =>
        Ok(await agent.ListResourcesAsync("image-builds", cancellationToken));

    [HttpGet("images/details")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> LocalImageDetails([FromQuery] string resourceId, CancellationToken cancellationToken) =>
        Ok(await agent.GetLocalImageDetailsAsync(resourceId, cancellationToken));

    [HttpPost("images/check-update")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> CheckImageUpdate([FromBody] ImageUpdateRequest request, CancellationToken cancellationToken) =>
        Ok(await agent.CheckImageUpdateAsync(request.ResourceId, request.Reference, cancellationToken));

    [HttpPost("applications/image-metadata")]
    public async Task<IActionResult> ApplicationImageMetadata([FromBody] ImageMetadataRequest request, CancellationToken cancellationToken) =>
        Ok(await agent.InspectApplicationImageAsync(request.Image, request.PullIfMissing, cancellationToken));

    [HttpGet("{area:regex(^(images|networks|volumes|compose-projects|databases|applications|systemd)$)}")]
    public async Task<IActionResult> Resources(string area, CancellationToken cancellationToken) => Ok(await queries.ListAsync(area, cancellationToken));

    [HttpPost("{area:regex(^(containers|docker|databases|backups|applications|compose-projects|host|config-repository|platform)$)}/{operation}/plan")]
    public async Task<IActionResult> Plan(string area, string operation, [FromBody] PlanRequest request, CancellationToken cancellationToken) =>
        area == "applications" && operation == "configure" ? BadRequest() :
        operation.Equals(ApplicationRestoreTrial.Action, StringComparison.OrdinalIgnoreCase) &&
            (area != "applications" || operation != ApplicationRestoreTrial.Action ||
             !await operations.CanRehearseAsync(request.ResourceId, request.Parameters, cancellationToken)) ? BadRequest() :
            Ok(await agent.PlanAsync(area, operation, request.ResourceId, request.Parameters ?? new Dictionary<string, string>(), cancellationToken));

    [HttpPost("{area:regex(^(containers|docker|databases|backups|applications|compose-projects|host|config-repository|platform|identity)$)}/{operation}")]
    public async Task<IActionResult> Enqueue(string area, string operation, [FromBody] OperationRequest request, CancellationToken cancellationToken)
    {
        var idempotencyKey = Request.Headers["Idempotency-Key"].FirstOrDefault() ?? request.IdempotencyKey;
        var requestJson = JsonSerializer.Serialize(new { resourceId = request.ResourceId, parameters = request.Parameters ?? new Dictionary<string, string>(), planHash = request.PlanHash });
        var command = new OperationCommand(area, operation, request.ResourceId, idempotencyKey, requestJson, request.PlanHash, request.Confirmed);
        var job = await operations.EnqueueAsync(User.RequireSubject(), HttpContext.TraceIdentifier, command, cancellationToken);
        return AcceptedAtAction(nameof(JobsController.Get), "Jobs", new { id = job.Id }, job);
    }

    public sealed record OperationRequest(string? ResourceId, string IdempotencyKey, IReadOnlyDictionary<string, string>? Parameters, string? PlanHash, bool Confirmed);
    public sealed record PlanRequest(string? ResourceId, IReadOnlyDictionary<string, string>? Parameters);
    public sealed record ImageMetadataRequest(string Image, bool PullIfMissing = false);
    public sealed record ApplicationConfigurationPlanRequest(string ResourceId, string ExpectedFingerprint, string InputTicket);
}
