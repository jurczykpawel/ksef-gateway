using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using KSeF.Client.Core.Interfaces.Clients;
using KSeF.Client.Core.Models.Sessions;
using KSeF.Client.Core.Models.Sessions.BatchSession;
using KSeF.Client.DI;
using KSeFGateway.Api.Auth;
using KSeFGateway.Api.Middleware;
using KSeFGateway.Api.Models;
using System.Text.Json.Serialization.Metadata;

namespace KSeFGateway.Api.Discovery;

public static partial class EndpointMapper
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() } // names from the KSeF docs; numbers still bind
    };

    public static void MapDiscoveredEndpoints(
        this WebApplication app,
        IReadOnlyList<EndpointMetadata> endpoints)
    {
        foreach (var endpoint in endpoints)
        {
            app.MapPost(endpoint.Route, CreateHandler(endpoint))
                .WithTags(endpoint.Tag)
                .WithName($"{endpoint.GroupName}_{endpoint.MethodName}");
        }
    }

    private static Delegate CreateHandler(EndpointMetadata endpoint)
    {
        return async (HttpContext context) => await EndpointErrorHandling.Guard(async () =>
        {
            if (ApiKeyAccess.AllowedNips(context) != null &&
                SdkEndpointPolicy.Select([endpoint], "safe").Count == 0)
                return Results.NotFound();

            var pool = context.RequestServices.GetRequiredService<TokenPool>();
            var ctxProvider = context.RequestServices.GetRequiredService<ContextProvider>();
            var ksefClient = context.RequestServices.GetRequiredService<IKSeFClient>();

            // For raw SDK endpoints: use X-KSeF-NIP header or default context
            var nip = ContextResolver.ResolveNip(context, ctxProvider);
            if (nip is null)
                return Results.Json(ApiResponse.Fail("No KSeF context. Set X-KSeF-NIP header or configure default."), statusCode: 400);

            object?[] args;
            string? usedToken = null;
            try
            {
                // Validate client-supplied identifiers and addresses before acquiring any KSeF token.
                var clientArgs = ApiKeyAccess.AllowedNips(context) != null
                    ? await BuildArguments(endpoint, context, "") : null;
                // Storage addresses are already signed, so calls without an access token need no login.
                var tokenParameter = endpoint.SdkMethod.GetParameters()
                    .FirstOrDefault(p => p.Name == "accessToken" && p.ParameterType == typeof(string));
                if (tokenParameter is null)
                    pool.SelectContext(nip);
                else if ((usedToken = await pool.GetAccessTokenAsync(nip, context.RequestAborted)) is null)
                    return Results.Json(ApiResponse.Fail($"Not authenticated with KSeF for NIP {nip}"), statusCode: 503);

                args = clientArgs ?? await BuildArguments(endpoint, context, usedToken ?? "");
                if (tokenParameter is not null)
                    args[tokenParameter.Position] = usedToken;
            }
            catch (JsonException)
            {
                return Results.Json(ApiResponse.Fail("Invalid JSON request body or parameter type."), statusCode: 400);
            }
            catch (NotSupportedException)
            {
                return Results.Json(ApiResponse.Fail("This route cannot take file content as JSON. Send each part directly to its address from partUploadRequests."), statusCode: 400);
            }
            catch (BadHttpRequestException ex)
            {
                return Results.Json(ApiResponse.Fail(ex.Message), statusCode: ex.StatusCode);
            }

            // SDK routes are never repeated: a rejected token is only dropped.
            return usedToken is null ? await Call() : await pool.ClearOnRejectionAsync(nip, usedToken, Call);

            async Task<IResult> Call()
            {
                object? result;
                try
                {
                    result = endpoint.SdkMethod.Invoke(ksefClient, args);
                }
                catch (TargetInvocationException ex) when (IsRefusal(ex.InnerException))
                {
                    return Results.Json(ApiResponse.Fail(ex.InnerException!.Message), statusCode: 400);
                }

                // Failed before its first wait, so nothing was sent.
                if (result is Task { Exception.InnerException: { } refusal } && IsRefusal(refusal))
                    return Results.Json(ApiResponse.Fail(refusal.Message), statusCode: 400);

                // Await if Task
                if (result is Task task)
                {
                    await task;

                    if (endpoint.ReturnType is not null)
                    {
                        // Get the Result property from Task<T>
                        var resultProp = task.GetType().GetProperty("Result");
                        var data = resultProp?.GetValue(task);
                        return Results.Json(ApiResponse.Ok(data!));
                    }

                    return Results.Json(new ApiResponse(true, null));
                }

                return Results.Json(ApiResponse.Ok(result!));
            }
        }, context.RequestServices.GetRequiredService<ILogger<Program>>(), $"{endpoint.GroupName}/{endpoint.MethodName} failed");
    }

    // How the SDK refuses data of the caller.
    private static bool IsRefusal(Exception? ex) =>
        ex is ArgumentException || ex?.GetType() == typeof(InvalidOperationException);

    private static async Task<object?[]> BuildArguments(
        EndpointMetadata endpoint,
        HttpContext context,
        string accessToken)
    {
        var sdkParams = endpoint.SdkMethod.GetParameters();
        var args = new object?[sdkParams.Length];

        // ContentLength can be unknown (chunked). Read once, including empty bodies.
        JsonElement? body = null;
        if (endpoint.BusinessParameters.Count > 0)
        {
            using var reader = new StreamReader(context.Request.Body, leaveOpen: true);
            var json = await reader.ReadToEndAsync(context.RequestAborted);
            if (!string.IsNullOrWhiteSpace(json))
            {
                body = JsonSerializer.Deserialize<JsonElement>(json, JsonOptions);
                if (body.Value.ValueKind is not (JsonValueKind.Object or JsonValueKind.Null))
                    throw new BadHttpRequestException("JSON request body must be an object.");
            }
        }
        var allowWholeBody = endpoint.BusinessParameters.Count == 1 &&
            JsonSerializerOptions.Default.GetTypeInfo(endpoint.BusinessParameters[0].ParameterType).Kind == JsonTypeInfoKind.Object;

        for (int i = 0; i < sdkParams.Length; i++)
        {
            var param = sdkParams[i];

            if (param.ParameterType == typeof(CancellationToken))
            {
                args[i] = context.RequestAborted;
            }
            else if (param.Name == "accessToken" && param.ParameterType == typeof(string))
            {
                args[i] = accessToken;
            }
            else
            {
                args[i] = ResolveParameter(param, body, allowWholeBody);
                RequireAllowed(param.Name!, args[i], context);
            }
        }

        return args;
    }

    // Also checked while binding: the SDK reports batch part send errors as one generic failure.
    private static void RequireAllowed(string name, object? value, HttpContext context)
    {
        switch (value)
        {
            case string number when name == "ksefNumber" || name.EndsWith("ReferenceNumber", StringComparison.OrdinalIgnoreCase):
                RequireNumber(number);
                break;
            case SessionsFilter { ReferenceNumber: string number }:
                RequireNumber(number);
                break;
            case string token when name == "continuationToken":
                RequireAscii(Regex.Unescape(token), name); // the SDK unescapes it into a header
                break;
            case string feature when name == "feature":
                RequireAscii(feature, name);
                break;
            case Uri address:
                RequireAddress(address, null);
                break;
            case OpenBatchSessionResponse { PartUploadRequests: { } parts }:
                foreach (var part in parts)
                {
                    if (part?.Url is { } url)
                        RequireAddress(url, part.Headers);
                    foreach (var header in part?.Headers?.Values ?? [])
                        RequireAscii(header, "partUploadRequests[].headers");
                }
                break;
        }

        void RequireAddress(Uri address, IDictionary<string, string>? headers)
        {
            var baseUrl = context.RequestServices.GetRequiredService<KSeFClientOptions>().BaseUrl;
            // The SDK appends relative addresses to the API base URL.
            var target = address.IsAbsoluteUri ? address : new Uri(baseUrl);
            OutboundScope.Require(target, baseUrl, null);
            foreach (var header in headers ?? new Dictionary<string, string>())
                if (header.Key.Equals("Host", StringComparison.OrdinalIgnoreCase))
                    OutboundScope.Require(target, baseUrl, header.Value);
        }
    }

    /// <summary>KSeF numbers and reference numbers become part of the request path.</summary>
    internal static void RequireAscii(string? value, string field)
    {
        // Line breaks and NUL cannot be sent in a header either.
        if (value?.Any(c => !char.IsAscii(c) || c is '\r' or '\n' or '\0') == true)
            throw new BadHttpRequestException($"'{field}' may contain only ASCII characters without line breaks.");
    }

    internal static void RequireNumber(string number)
    {
        if (!NumberRegex().IsMatch(number))
            throw new BadHttpRequestException("KSeF numbers and reference numbers may contain only letters, digits and hyphens.");
    }

    [GeneratedRegex(@"^[A-Za-z0-9-]+\z")]
    private static partial Regex NumberRegex();

    private static object? ResolveParameter(ParameterInfo param, JsonElement? body, bool allowWholeBody)
    {
        if (body is { ValueKind: JsonValueKind.Object } value)
        {
            if (value.TryGetProperty(param.Name!, out var property))
            {
                if (property.ValueKind != JsonValueKind.Null || param.HasDefaultValue)
                    return property.Deserialize(param.ParameterType, JsonOptions);
            }
            else if (allowWholeBody)
            {
                return value.Deserialize(param.ParameterType, JsonOptions);
            }
        }

        if (param.HasDefaultValue)
            return param.DefaultValue;

        throw new BadHttpRequestException($"Missing required parameter '{param.Name}'.");
    }
}
