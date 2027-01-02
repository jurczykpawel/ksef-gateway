using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using GatewayHost = KSeFGateway.Api.Tests.Endpoints.OutboundScopeTests.GatewayHost;

namespace KSeFGateway.Api.Tests.Endpoints;

/// <summary>/openapi/v1.json has to be enough to generate a client of the gateway.</summary>
public class OpenApiDocumentTests
{
    private static readonly string[] GatewayErrors = ["400", "401", "403", "404", "429", "502", "503", "504"];

    private static async Task<JsonObject> Document(GatewayHost host)
    {
        using var http = host.Client("host-key");
        return JsonNode.Parse(await http.GetStringAsync("/openapi/v1.json"))!.AsObject();
    }

    private static IEnumerable<(string Name, string Path, JsonObject Value)> Operations(JsonObject document) =>
        from path in document["paths"]!.AsObject()
        from operation in path.Value!.AsObject()
        select ($"{operation.Key.ToUpperInvariant()} {path.Key}", path.Key, operation.Value!.AsObject());

    private static JsonObject Contract() => JsonNode.Parse(
        File.ReadAllText(Path.Combine(KsefV2ReadTests.DocsRoot(), "vendor", "ksef-openapi", "open-api.json")))!.AsObject();

    private static IEnumerable<string> References(JsonNode? node) => node switch
    {
        JsonObject value => value.SelectMany(p => p.Key == "$ref" ? [(string)p.Value!] : References(p.Value)),
        JsonArray array => array.SelectMany(References),
        _ => []
    };

    [Theory]
    [InlineData("safe")]
    [InlineData("all")]
    public async Task Document_ListsExactlyTheExposedRoutes(string selection)
    {
        await using var host = await GatewayHost.Start(selection);
        var document = await Document(host);
        var exposed = host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Select(e => (Method: e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Single(), Path: e.RoutePattern.RawText!))
            .Where(e => e.Path.StartsWith("/ksef/", StringComparison.Ordinal))
            .Select(e => $"{e.Method} {e.Path}");
        Assert.Equal(exposed.Order(), Operations(document).Select(o => o.Name).Order());
        Assert.Equal("3.0.4", (string)document["openapi"]!);
    }

    [Theory]
    [InlineData("safe")]
    [InlineData("all")]
    public async Task EveryReference_HasATarget_AndOnlyReferencedSchemasOfTheContractAreAttached(string selection)
    {
        await using var host = await GatewayHost.Start(selection);
        var document = await Document(host);
        var schemas = document["components"]!["schemas"]!.AsObject();
        var used = References(document).ToHashSet();
        Assert.All(used, reference => Assert.True(reference.StartsWith("#/components/schemas/")
            && schemas.ContainsKey(reference.Split('/')[^1]), reference));
        Assert.All(schemas.Where(s => s.Key.StartsWith("Mf", StringComparison.Ordinal)),
            s => Assert.Contains("#/components/schemas/" + s.Key, used));
    }

    [Fact]
    public async Task EveryOperation_TakesTheGatewayKeyAndDescribesItsErrors()
    {
        await using var host = await GatewayHost.Start("all");
        var document = await Document(host);
        var schemes = document["components"]!["securitySchemes"]!.AsObject();
        var scheme = Assert.Single(schemes);
        Assert.Equal(("apiKey", "header", "X-Api-Key"),
            ((string)scheme.Value!["type"]!, (string)scheme.Value["in"]!, (string)scheme.Value["name"]!));
        Assert.All(Operations(document), operation =>
        {
            var requirement = Assert.Single(operation.Value["security"]!.AsArray())!.AsObject();
            Assert.Equal(scheme.Key, Assert.Single(requirement).Key);
            var responses = operation.Value["responses"]!.AsObject();
            foreach (var status in GatewayErrors)
                Assert.Contains("#/components/schemas/ApiResponse", References(responses[status]?["content"]?["application/json"]));
            Assert.NotNull(responses["429"]!["headers"]!["Retry-After"]);
        });
        Assert.Contains("\"unknown\"", document["components"]!["schemas"]!["ApiResponse"]!.ToJsonString());
    }

    [Fact]
    public async Task OperationsOfTheContract_KeepItsParametersBodiesResponsesAndSchemas()
    {
        await using var host = await GatewayHost.Start("all");
        var document = await Document(host);
        // The only change to what the Ministry wrote: a prefix of the schema names.
        var contract = JsonNode.Parse(Contract().ToJsonString().Replace("#/components/schemas/", "#/components/schemas/Mf"))!;
        var operations = Operations(document).Where(o => o.Path.StartsWith("/ksef/v2/", StringComparison.Ordinal)).ToArray();
        Assert.NotEmpty(operations);
        foreach (var (name, path, operation) in operations)
        {
            var original = contract["paths"]![path[8..]]![name.Split(' ')[0].ToLowerInvariant()]!.AsObject();
            static IEnumerable<string> Parameters(JsonNode value) =>
                (value["parameters"]?.AsArray() ?? []).Select(p => $"{p!["in"]} {p["name"]}");
            var company = original.ContainsKey("security") ? new[] { "header X-KSeF-NIP" } : [];
            Assert.Equal(Parameters(original).Concat(company).Order(), Parameters(operation).Order());
            AssertSame(original["requestBody"], operation["requestBody"], name);

            var responses = operation["responses"]!.AsObject();
            var expected = original["responses"]!.AsObject();
            Assert.Equal(expected.Select(r => r.Key).Union(GatewayErrors).Order(), responses.Select(r => r.Key).Order());
            foreach (var (status, response) in expected)
            foreach (var (type, content) in response!["content"]?.AsObject() ?? [])
            {
                var actual = responses[status]!["content"]![type]!["schema"]!;
                if (GatewayErrors.Contains(status) && type == "application/json")
                    actual = actual["anyOf"]![0]!; // the gateway's own error is the other shape
                AssertSame(content!["schema"], actual, $"{name} {status} {type}");
            }
        }
        var schemas = document["components"]!["schemas"]!.AsObject();
        foreach (var (name, schema) in contract["components"]!["schemas"]!.AsObject())
            if (schemas.TryGetPropertyValue("Mf" + name, out var attached))
                AssertSame(schema, attached, name);
    }

    private static void AssertSame(JsonNode? expected, JsonNode? actual, string where) =>
        Assert.True(JsonNode.DeepEquals(expected, actual), $"{where}\ncontract: {expected?.ToJsonString()}\ndocument: {actual?.ToJsonString()}");

    [Fact]
    public async Task OwnRoutes_DescribeBodiesAndTheFieldsTheyReturn()
    {
        await using var host = await GatewayHost.Start();
        var document = await Document(host);
        var schemas = document["components"]!["schemas"]!;
        var operations = Operations(document).ToDictionary(o => o.Name, o => o.Value);
        JsonNode Resolve(JsonNode schema) => schema["$ref"] is { } reference ? schemas[((string)reference!).Split('/')[^1]]!
            : schema["oneOf"] is JsonArray nullable ? Resolve(nullable[1]!) : schema; // [null, type]

        foreach (var (route, type) in new[] { ("POST /ksef/send", "application/xml"), ("POST /ksef/send/json", "application/json"),
            ("POST /ksef/invoice", "application/json") })
            Assert.NotNull(operations[route]["requestBody"]!["content"]![type]!["schema"]);
        Assert.Equal("binary", (string)operations["GET /ksef/invoice/{ksefNumber}/pdf"]["responses"]!["200"]!["content"]!["application/pdf"]!["schema"]!["format"]!);
        Assert.Equal("string", (string)operations["GET /ksef/invoice/{ksefNumber}"]["responses"]!["200"]!["content"]!["application/xml"]!["schema"]!["type"]!);

        // The recorded answers of the routes are the truth the schemas are compared with.
        var examples = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Endpoints", "route-examples.approved.json")))!.AsArray();
        var compared = new HashSet<string>();
        void Compare(JsonNode schema, JsonNode? value, string where)
        {
            schema = Resolve(schema);
            if (value is JsonArray array)
                foreach (var item in array) Compare(schema["items"]!, item, where);
            else if (value is JsonObject fields)
            {
                var described = schema["properties"]!.AsObject();
                Assert.True(fields.All(f => described.ContainsKey(f.Key)), $"{where}: {fields.ToJsonString()} / {described.ToJsonString()}");
                foreach (var required in schema["required"]?.AsArray() ?? [])
                    Assert.True(fields.ContainsKey((string)required!), $"{where}: required {required} is missing");
                foreach (var (name, child) in fields)
                    Compare(described[name]!, child, where);
            }
        }
        foreach (var example in examples)
        {
            var route = $"{example!["method"]} {((string)example["url"]!).Split('?')[0]}";
            if ((int)example["response"]!["status"]! != 200 || route.Contains("/v2/") || route.Contains("/invoice/")
                || !operations.TryGetValue(route, out var operation) || operation["responses"]!["200"]!["content"] is not { } content)
                continue;
            Compare(content["application/json"]!["schema"]!, example["response"]!["body"], (string)example["name"]!);
            compared.Add(route);
        }
        Assert.Equal(8, compared.Count);
    }
}
