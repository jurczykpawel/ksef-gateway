using KSeFGateway.Api.Auth;
using KSeFGateway.Api.Licensing;
using KSeFGateway.Api.Models;
using Microsoft.AspNetCore.Mvc;

namespace KSeFGateway.Api.Endpoints;

public static class HealthEndpoints
{
    public static void MapHealthEndpoints(this WebApplication app, int discoveredCount, int exposedCount)
    {
        var revision = app.Configuration["GATEWAY_REVISION"]; // set in published images
        app.MapGet("/health", () => string.IsNullOrEmpty(revision)
            ? Results.Json(new { status = "ok" })
            : Results.Json(new { status = "ok", revision }))
        .WithTags("System")
        .WithName("health")
        .ExcludeFromDescription();

        app.MapGet("/ksef/status", (
            [FromServices] TokenPool pool,
            [FromServices] ContextProvider ctxProvider,
            [FromServices] LicenseService licenseService,
            [FromServices] KsefEnvironment environment,
            HttpContext httpContext) =>
        {
            var allStates = pool.GetAllStates();
            var activeContexts = ApiKeyAccess.VisibleContexts(httpContext, ctxProvider);
            var contexts = activeContexts.Select(c =>
            {
                var state = allStates.GetValueOrDefault(c.Nip) ?? new AuthState();
                return new ContextStatus(c.Nip, c.Label, state.IsAuthenticated, state.AccessTokenExpiresAt,
                    c.Nip == ApiKeyAccess.DefaultNip(httpContext, ctxProvider));
            });

            if (ApiKeyAccess.AllowedNips(httpContext) != null)
                return Results.Json(ApiResponse.Ok(new { contexts }));

            return Results.Json(ApiResponse.Ok(new GatewayStatus
            {
                DiscoveredEndpoints = discoveredCount,
                ExposedEndpoints = exposedCount,
                Mode = activeContexts.Count > 1 ? "multi-nip" : "single-nip",
                Environment = environment.Name,
                Contexts = contexts,
                License = new LicenseStatus(
                    licenseService.IsLicensed,
                    licenseService.IsLicensed ? null : licenseService.MaxNips,
                    activeContexts.Count,
                    licenseService.Claims?.Email,
                    licenseService.Claims?.Exp is long exp ? DateTimeOffset.FromUnixTimeSeconds(exp) : null)
            }));
        })
        .WithTags("System")
        .WithName("ksef_status")
        .Produces<Answer<GatewayStatus>>();
    }
}
