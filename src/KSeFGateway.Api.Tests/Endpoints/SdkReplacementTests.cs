using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using KSeFGateway.Api.Discovery;
using GatewayHost = KSeFGateway.Api.Tests.Endpoints.OutboundScopeTests.GatewayHost;

namespace KSeFGateway.Api.Tests.Endpoints;

/// <summary>Every SDK route is deprecated and names what replaces it: see Discovery/sdk-replacements.json.</summary>
public class SdkReplacementTests
{
    private static string[] ContractRoutes() => JsonNode.Parse(File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "Discovery", "sdk-contract.approved.json")))!.AsArray()
        .Select(r => ((string)r!["route"]!)["/ksef/".Length..]).ToArray();

    private static JsonObject Replacements()
    {
        using var stream = typeof(Program).Assembly.GetManifestResourceStream("sdk-replacements.json")!;
        return JsonNode.Parse(stream)!.AsObject();
    }

    private static async Task<JsonObject> Document(GatewayHost host)
    {
        using var http = host.Client("host-key");
        return JsonNode.Parse(await http.GetStringAsync("/openapi/v1.json"))!.AsObject();
    }

    [Fact]
    public void EveryRouteOfTheSdk_HasAnEntry_AndNoOther()
    {
        var entries = Replacements();
        Assert.Equal(ContractRoutes().Order(), entries.Select(e => e.Key).Order());
        Assert.All(entries, e => Assert.Equal(e.Value!["v2"] is null ? ["note", "notePl"] : ["v2"],
            e.Value.AsObject().Select(p => p.Key)));
    }

    [Fact]
    public void EveryReplacement_IsAnOperationOfTheContract()
    {
        var operations = KsefOperations.Select("all").Select(o => $"{o.Method} {o.Path}").ToHashSet();
        Assert.All(Replacements().Where(e => e.Value!["v2"] != null),
            e => Assert.Contains((string)e.Value!["v2"]!, operations));
    }

    [Fact]
    public async Task Replacement_IsTheAddressWhichTheSdkCalls()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
        var operations = KsefOperations.Select("all");
        var entries = Replacements();
        await using var host = await GatewayHost.Start("all");
        using var http = host.Client("host-key");
        http.DefaultRequestHeaders.Add("X-KSeF-NIP", "1111111111");
        var wrong = new List<string>();
        var silent = new List<string>();
        foreach (var endpoint in SdkReflector.DiscoverEndpoints())
        {
            var route = $"{endpoint.GroupName}/{endpoint.MethodName}";
            var body = new JsonObject(endpoint.BusinessParameters.Select(p => KeyValuePair.Create(p.Name!,
                JsonSerializer.SerializeToNode(RouteExamplesTests.Fill(p.ParameterType), p.ParameterType, options))));
            // A collective identifier takes two invoices or more; Fill puts one into a list.
            if (endpoint.MethodName == "generate-collective-identifier")
                foreach (var list in body["request"]!.AsObject().Select(p => p.Value).OfType<JsonArray>())
                    list.Add(list[0]!.DeepClone());
            host.Requests.Clear();
            using var response = await http.PostAsync(endpoint.Route, new StringContent(body.ToJsonString()));
            if (host.Requests.Count == 0)
            {
                silent.Add(route);
                continue;
            }
            // "text" is what Fill puts into every string, path parameters included.
            var called = operations.Where(o => host.Requests.Contains(
                    $"{o.Method} /v2{Regex.Replace(o.Path, @"\{\w+\}", "text")}"))
                .Select(o => $"{o.Method} {o.Path}").SingleOrDefault();
            var listed = (string?)entries[route]?["v2"];
            if (called != listed)
                wrong.Add($"{route}: listed {listed ?? "none"}, SDK calls {string.Join(", ", host.Requests)}");
        }
        // Only the route which cannot be called with JSON stays unconfirmed; it is listed by reading the SDK.
        Assert.Equal(["batch-session/send-batch-parts-with-stream"], silent);
        Assert.Null(entries[silent[0]]!["v2"]);
        Assert.Empty(wrong);
    }

    [Theory]
    [InlineData("safe")]
    [InlineData("all")]
    public async Task ExactlyTheSdkRoutes_AreDeprecated_AndNameTheirReplacement(string selection)
    {
        await using var host = await GatewayHost.Start(selection);
        var paths = (await Document(host))["paths"]!.AsObject()
            .Where(p => !p.Key.StartsWith("/ksef/v2/", StringComparison.Ordinal))
            .SelectMany(p => p.Value!.AsObject(), (p, o) => (Route: p.Key, Operation: o.Value!)).ToArray();
        var expected = SdkEndpointPolicy.Select(SdkReflector.DiscoverEndpoints(), selection).Select(e => e.Route);
        var deprecated = paths.Where(p => (bool?)p.Operation["deprecated"] == true).ToArray();
        Assert.Equal(expected.Order(), deprecated.Select(p => p.Route).Order());

        var entries = Replacements();
        var exposed = KsefOperations.Select(selection).Select(o => $"{o.Method} {o.Path}").ToHashSet();
        var groups = KsefOperations.Select("all").ToDictionary(o => $"{o.Method} {o.Path}", o => o.Group);
        Assert.All(deprecated, p =>
        {
            var entry = entries[p.Route["/ksef/".Length..]]!;
            var text = (string)p.Operation["description"]!;
            if (entry["v2"] is not { } v2)
            {
                Assert.Contains((string)entry["note"]!, text);
                return;
            }
            var parts = ((string)v2!).Split(' ');
            Assert.Contains($"`{parts[0]} /ksef/v2{parts[1]}`", text);
            if (exposed.Contains((string)v2!))
                Assert.DoesNotContain("KSEF_SDK_ENDPOINTS", text);
            else
            {
                Assert.Contains("KSEF_SDK_ENDPOINTS", text);
                Assert.Contains($"`{groups[(string)v2!] ?? "all"}`", text);
            }
        });
    }

    [Fact]
    public async Task Tags_AreTheFullNamesOfTheSdkClients()
    {
        await using var host = await GatewayHost.Start("all");
        var paths = (await Document(host))["paths"]!.AsObject();
        Assert.All(SdkReflector.DiscoverEndpoints(), e => Assert.Equal(e.InterfaceName[1..^"Client".Length],
            (string)paths[e.Route]!["post"]!["tags"]![0]!));
        Assert.Equal("InvoiceDownload", (string)paths["/ksef/invoice-download/get-invoice"]!["post"]!["tags"]![0]!);
    }

    [Theory]
    [InlineData("migration-v2.md", "note")]
    [InlineData("migration-v2.pl.md", "notePl")]
    public void GuideTable_MatchesTheList(string file, string note)
    {
        var rows = Regex.Matches(File.ReadAllText(Path.Combine(DocsTests.Root, "docs", file)),
                @"^\| `POST /ksef/(?!v2/)([^`]+)` \| (.+?) \|\r?$", RegexOptions.Multiline)
            .Select(m => $"{m.Groups[1].Value} | {m.Groups[2].Value}");
        var expected = Replacements().Select(e => $"{e.Key} | " + (e.Value!["v2"] is { } v2
            ? $"`{((string)v2!).Replace(" /", " /ksef/v2/")}`" : (string)e.Value[note]!));
        Assert.Equal(expected.Order(), rows.Order());
    }
}
