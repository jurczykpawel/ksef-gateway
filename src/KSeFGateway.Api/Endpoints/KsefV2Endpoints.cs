using System.Net;
using System.Net.Http.Headers;
using KSeF.Client.Core.Exceptions;
using KSeFGateway.Api.Auth;
using KSeFGateway.Api.Discovery;
using KSeFGateway.Api.Middleware;
using KSeFGateway.Api.Models;
using Microsoft.AspNetCore.WebUtilities;

namespace KSeFGateway.Api.Endpoints;

/// <summary>/ksef/v2: requests and answers of the official KSeF API, passed through unchanged.</summary>
public static class KsefV2Endpoints
{
    public const string ClientName = "ksef-v2";

    // An allow list: the gateway's own headers never leave it.
    private static readonly string[] RequestHeaders = ["Accept", "x-continuation-token", "X-Error-Format", "X-KSeF-Feature"];
    private static readonly string[] ResponseHeaders = ["Retry-After", "x-continuation-token", "X-System-Warning", "Deprecation", "Sunset",
        "x-ms-meta-hash", "x-ms-meta-acquisition-date", "x-ms-meta-permanent-storage-date"];

    /// <summary>Counted against the same KSeF limits as the SDK; no redirects and no cookies shared between contexts.</summary>
    public static void AddKsefV2Client(this IServiceCollection services) =>
        services.AddHttpClient(ClientName).AddKsefOperationRateLimiting()
            .ConfigurePrimaryHttpMessageHandler((handler, _) =>
            {
                if (handler is SocketsHttpHandler transport) transport.UseCookies = false;
            });

    public static void MapKsefV2Endpoints(this WebApplication app, IReadOnlyList<KsefOperation> operations)
    {
        var logger = app.Services.GetRequiredService<ILogger<Program>>();
        foreach (var operation in operations)
            app.MapMethods("/ksef/v2" + operation.Path, [operation.Method], (Delegate)((HttpContext context) =>
                    EndpointErrorHandling.Guard(() => Forward(context, operation, logger), logger)))
                .WithMetadata(operation)
                .ExcludeFromDescription(); // described from the contract, see OpenApiRoutes
    }

    private static async Task<IResult> Forward(HttpContext context, KsefOperation operation, ILogger logger)
    {
        if (ApiKeyAccess.AllowedNips(context) != null && !SdkEndpointPolicy.IsSafeGroup(operation.Group))
            return Results.NotFound();

        var path = operation.Path;
        foreach (var (name, value) in context.Request.RouteValues)
        {
            EndpointMapper.RequireNumber((string)value!);
            path = path.Replace($"{{{name}}}", (string)value!);
        }
        foreach (var name in RequestHeaders)
            EndpointMapper.RequireAscii(context.Request.Headers[name], name);
        // Name by name: Query.Keys would merge spellings which differ in case only.
        foreach (var parameter in new QueryStringEnumerable(context.Request.QueryString.Value))
            if (parameter.DecodeName().ToString() is var key && !operation.Query.Contains(key))
                return Results.Json(ApiResponse.Fail($"Unknown query parameter '{key}'."), statusCode: 400);

        var services = context.RequestServices;
        var url = services.GetRequiredService<KsefEnvironment>().BaseUrl + "/v2" + path + context.Request.QueryString.ToUriComponent();
        byte[]? body = null;
        if (operation.Method == "POST")
        {
            using var buffer = new MemoryStream();
            await context.Request.Body.CopyToAsync(buffer, context.RequestAborted);
            body = buffer.ToArray();
        }

        if (!operation.NeedsToken)
            return await Send(null);

        var pool = services.GetRequiredService<TokenPool>();
        var nip = ContextResolver.ResolveNip(context, services.GetRequiredService<ContextProvider>());
        if (nip is null)
            return Results.Json(ApiResponse.Fail("No KSeF context. Set X-KSeF-NIP header or configure default."), statusCode: 400);
        var accessToken = await pool.GetAccessTokenAsync(nip, context.RequestAborted);
        if (accessToken is null)
            return Results.Json(ApiResponse.Fail($"Not authenticated with KSeF for NIP {nip}"), statusCode: 503);

        // A write reaches KSeF at most once, so it is not repeated after a new login.
        return operation.IsRead
            ? await pool.ReadAsync(nip, accessToken, Send, context.RequestAborted)
            : await pool.ClearOnRejectionAsync(nip, accessToken, () => Send(accessToken));

        async Task<IResult> Send(string? token)
        {
            using var request = new HttpRequestMessage(new HttpMethod(operation.Method), url);
            if (body is not null)
            {
                request.Content = new ByteArrayContent(body);
                if (context.Request.ContentType is { } type) request.Content.Headers.TryAddWithoutValidation("Content-Type", type);
            }
            foreach (var name in RequestHeaders)
                if (context.Request.Headers.TryGetValue(name, out var values))
                    request.Headers.TryAddWithoutValidation(name, (IEnumerable<string?>)values);
            if (token is not null)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            using var client = services.GetRequiredService<IHttpClientFactory>().CreateClient(ClientName);
            HttpResponseMessage received;
            try
            {
                // The whole body is read here as well, so a cut-off answer fails here too.
                received = await client.SendAsync(request, context.RequestAborted);
            }
            catch (Exception ex) when (!operation.IsRead && !context.RequestAborted.IsCancellationRequested && MayHaveArrived(ex))
            {
                logger.LogError(ex, "KSeF did not answer a write {CorrelationId}", context.TraceIdentifier);
                var timedOut = ex is not HttpRequestException;
                return Results.Json(ApiResponse.Fail(
                    (timedOut ? "KSeF request timeout" : "KSeF is unreachable") + "; the result is unknown. Check it before repeating the request.",
                    new { status = "unknown" }), statusCode: timedOut ? 504 : 502);
            }
            using var response = received;
            // 401 from the gateway means a wrong X-Api-Key, so a rejected KSeF token ends as 502.
            if (response.StatusCode == HttpStatusCode.Unauthorized && token is not null)
                throw new KsefApiException("KSeF rejected the access token", HttpStatusCode.Unauthorized, null!, null!);

            var answer = await response.Content.ReadAsByteArrayAsync(context.RequestAborted);
            context.Response.StatusCode = (int)response.StatusCode;
            if (response.Content.Headers.NonValidated.TryGetValues("Content-Type", out var contentType))
                context.Response.ContentType = contentType.ToString();
            foreach (var name in ResponseHeaders)
                if (response.Headers.NonValidated.TryGetValues(name, out var values))
                    context.Response.Headers[name] = values.ToString();
            if (answer.Length > 0)
                await context.Response.Body.WriteAsync(answer, context.RequestAborted);
            return Results.Empty;
        }
    }

    // False only when no connection was made, so KSeF cannot have the request.
    private static bool MayHaveArrived(Exception ex) => ex is TimeoutException or OperationCanceledException { InnerException: TimeoutException }
        || ex is HttpRequestException
        {
            HttpRequestError: not (HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError
                or HttpRequestError.SecureConnectionError)
        };
}
