using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using KSeFGateway.Api.Auth;
using KSeFGateway.Api.Middleware;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
// Microsoft.OpenApi 3 (.NET 11) has an interface where 2 (.NET 10, the Lambda image) has the class.
#if NET11_0_OR_GREATER
using MediaType = Microsoft.OpenApi.IOpenApiMediaType;
#else
using MediaType = Microsoft.OpenApi.OpenApiMediaType;
#endif

namespace KSeFGateway.Api.Discovery;

/// <summary>What the document says about every route: the /ksef/v2 operations, the gateway key and the errors.</summary>
internal static partial class OpenApiRoutes
{
    private const string SchemaPath = "#/components/schemas/";
    private static readonly int[] Errors = [400, 401, 403, 404, 429, 502, 503, 504];

    // The envelope of the gateway's own errors, see Models/ApiResponse.cs.
    private const string ErrorSchema = """
        {"type":"object","required":["success"],"properties":{
          "success":{"type":"boolean"},"error":{"type":"string","nullable":true},"correlationId":{"type":"string"},
          "errors":{"type":"array","items":{"type":"object","properties":{"field":{"type":"string"},"message":{"type":"string"}}}},
          "data":{"type":"object","nullable":true,"description":"Set by sends and writes. status unknown: KSeF may have accepted the request, check before repeating it.",
            "properties":{"status":{"type":"string","enum":["unknown","rejected"]},"code":{"type":"integer"},
              "sessionReferenceNumber":{"type":"string"},"invoiceReferenceNumber":{"type":"string","nullable":true},
              "originalKsefNumber":{"type":"string"},"originalSessionReferenceNumber":{"type":"string"}}}}}
        """;

    [GeneratedRegex(SchemaPath + "(Mf[^\"]+)")]
    private static partial Regex ContractReference();

    public static Task Describe(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken ct)
    {
        var exposed = context.ApplicationServices.GetRequiredService<EndpointDataSource>().Endpoints
            .Select(e => e.Metadata.GetMetadata<KsefOperation>()).OfType<KsefOperation>().ToArray();
        var (paths, schemas) = FromContract(exposed);
        foreach (var (route, item) in paths)
            document.Paths.Add(route, item);
        document.Components ??= new();
        document.Components.Schemas ??= new Dictionary<string, IOpenApiSchema>();
        foreach (var (name, schema) in schemas)
            document.Components.Schemas.Add(name, Verbatim(schema!));
        document.Components.SecuritySchemes = new Dictionary<string, IOpenApiSecurityScheme>
        {
            ["ApiKey"] = new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = ApiKeyMiddleware.HeaderName }
        };

        var anonymous = exposed.Where(o => !o.NeedsToken).Select(o => "/ksef/v2" + o.Path)
            .Append("/ksef/status").Append("/ksef/contexts").ToHashSet();
        foreach (var (route, item) in document.Paths)
        foreach (var operation in item.Operations!.Values)
            AddGatewayParts(document, operation, !anonymous.Contains(route));
        Deprecate(document, exposed);

        if (document.Paths.TryGetValue("/ksef/send/json", out var json))
            json.Operations![HttpMethod.Post].RequestBody = new OpenApiRequestBody
            {
                Required = true,
                Description = "FA(3) invoice in the xml-js compact format.",
                Content = new Dictionary<string, MediaType> { ["application/json"] = new OpenApiMediaType { Schema = new OpenApiSchema { Type = JsonSchemaType.Object } } }
            };
        // A file has no .NET type which the library would describe as binary.
        if (document.Paths.TryGetValue("/ksef/invoice/{ksefNumber}/pdf", out var pdf)
            && pdf.Operations![HttpMethod.Get].Responses!["200"] is OpenApiResponse file)
            file.Content = new Dictionary<string, MediaType>
            {
                ["application/pdf"] = new OpenApiMediaType { Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "binary" } }
            };
        return Task.CompletedTask;
    }

    private sealed record Replacement(string? V2, string? Note);

    // Marks the SDK routes and names what replaces each of them, see sdk-replacements.json.
    private static void Deprecate(OpenApiDocument document, IReadOnlyList<KsefOperation> exposed)
    {
        using var stream = typeof(OpenApiRoutes).Assembly.GetManifestResourceStream("sdk-replacements.json")!;
        var all = KsefOperations.Select("all");
        foreach (var (route, replacement) in JsonSerializer.Deserialize<Dictionary<string, Replacement>>(stream, JsonSerializerOptions.Web)!)
        {
            if (!document.Paths.TryGetValue("/ksef/" + route, out var item))
                continue;
            var operation = item.Operations![HttpMethod.Post];
            operation.Deprecated = true;
            if (replacement.V2 is not { } v2)
            {
                operation.Description = "Deprecated. " + replacement.Note;
                continue;
            }
            operation.Description = $"Deprecated: use `{v2.Replace(" /", " /ksef/v2/")}`. See docs/migration-v2.md in the repository.";
            if (!exposed.Any(o => $"{o.Method} {o.Path}" == v2))
                operation.Description += " This installation does not expose it: set KSEF_SDK_ENDPOINTS to a comma-separated list " +
                    $"of every group you need, `{all.First(o => $"{o.Method} {o.Path}" == v2).Group ?? "all"}` among them, or to `all`.";
        }
    }

    // The operations and the schemas they lead to, as the Ministry wrote them; only the schema names get a prefix.
    private static (OpenApiPaths, JsonObject) FromContract(IReadOnlyList<KsefOperation> exposed)
    {
        using var reader = new StreamReader(typeof(OpenApiRoutes).Assembly.GetManifestResourceStream("ksef-openapi.json")!);
        var contract = JsonNode.Parse(reader.ReadToEnd().Replace(SchemaPath, SchemaPath + "Mf"))!;

        var paths = new JsonObject();
        foreach (var operation in exposed)
        {
            var route = "/ksef/v2" + operation.Path;
            var method = operation.Method.ToLowerInvariant();
            paths[route] ??= new JsonObject();
            paths[route]![method] = contract["paths"]![operation.Path]![method]!.DeepClone();
        }

        var schemas = new JsonObject { ["ApiResponse"] = JsonNode.Parse(ErrorSchema) };
        var wanted = new Queue<JsonNode>([paths]);
        while (wanted.TryDequeue(out var node))
            foreach (Match reference in ContractReference().Matches(node.ToJsonString()))
                if (reference.Groups[1].Value is var name && !schemas.ContainsKey(name))
                    wanted.Enqueue(schemas[name] = contract["components"]!["schemas"]![name[2..]]!.DeepClone());

        var part = new JsonObject
        {
            ["openapi"] = "3.0.4",
            ["info"] = new JsonObject { ["title"] = "KSeF", ["version"] = "2" },
            ["paths"] = paths
        };
        return (OpenApiDocument.Parse(part.ToJsonString(), "json").Document!.Paths, schemas);
    }

    // The object model of the library drops "nullable" next to "allOf", so the schemas are written as they are.
    private static IOpenApiSchema Verbatim(JsonNode schema) => new OpenApiSchema
    {
        Extensions = schema.AsObject().ToDictionary(p => p.Key, p => (IOpenApiExtension)new JsonNodeExtension(p.Value!.DeepClone()))
    };

    // Replaces the KSeF token of the contract with the gateway key and adds what the gateway itself accepts and answers.
    private static void AddGatewayParts(OpenApiDocument document, OpenApiOperation operation, bool choosesCompany)
    {
        operation.Security = [new() { [new OpenApiSecuritySchemeReference("ApiKey", document)] = [] }];
        if (choosesCompany)
            (operation.Parameters ??= []).Add(new OpenApiParameter
            {
                Name = ContextResolver.NipHeader, In = ParameterLocation.Header,
                Description = "NIP of the company, when the gateway serves more than one.",
                Schema = new OpenApiSchema { Type = JsonSchemaType.String }
            });

        var error = new OpenApiSchemaReference("ApiResponse", document);
        foreach (var status in Errors)
        {
            var key = status.ToString();
            if (!operation.Responses!.TryGetValue(key, out var response))
                operation.Responses[key] = response = new OpenApiResponse { Description = "Gateway error", Content = new Dictionary<string, MediaType>() };
            var content = response.Content!;
            content["application/json"] = !content.TryGetValue("application/json", out var ofKsef)
                ? new OpenApiMediaType { Schema = error }
                : new OpenApiMediaType { Schema = new OpenApiSchema { AnyOf = [ofKsef.Schema!, error] }, Example = ofKsef.Example, Examples = ofKsef.Examples };
            if (status is 429 or 503 && response is OpenApiResponse { } answer)
                (answer.Headers ??= new Dictionary<string, IOpenApiHeader>()).TryAdd("Retry-After",
                    new OpenApiHeader { Description = "Seconds to wait.", Schema = new OpenApiSchema { Type = JsonSchemaType.Integer } });
        }
    }
}
