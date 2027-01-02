using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using KSeFGateway.Api.Discovery;

namespace KSeFGateway.Api.Tests.Endpoints;

/// <summary>Real SDK: what it refuses before sending anything is the caller's mistake, on every route.</summary>
public class SdkRefusalTests
{
    private static readonly JsonSerializerOptions Options =
        new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    [Fact]
    public async Task IncompleteData_IsNeverAGatewayError()
    {
        await using var host = await OutboundScopeTests.GatewayHost.Start("all");
        using var http = host.Client("host-key");
        http.DefaultRequestHeaders.Add("X-KSeF-NIP", "1111111111");
        var refused = new HashSet<string>();
        var wrong = new List<string>();
        foreach (var endpoint in SdkReflector.DiscoverEndpoints())
            foreach (var body in Bodies(endpoint))
            {
                host.Requests.Clear();
                using var response = await http.PostAsync(endpoint.Route, new StringContent(body));
                var status = (int)response.StatusCode;
                if (status >= 500 || status == 400 && !host.Requests.IsEmpty)
                    wrong.Add($"{status} {endpoint.Route} {body}");
                if (status == 400 && host.Requests.IsEmpty)
                    refused.Add(endpoint.MethodName);
            }
        Assert.Empty(wrong);
        Assert.Superset(new HashSet<string> { "generate-collective-identifier", "send-batch-parts", "send-batch-parts-with-stream" }, refused);
    }

    [Theory]
    [InlineData("collective-identifiers/generate-collective-identifier", """{"request":{"invoices":[]}}""", "co najmniej 2 faktur")]
    [InlineData("certificate/revoke-certificate", """{"requestPayload":{},"serialNumber":""}""", "serialNumber")]
    [InlineData("batch-session/send-batch-parts-with-stream", """{"openBatchSessionResponse":{},"parts":[{"dataStream":{}}]}""", "partUploadRequests")]
    public async Task Refusal_SaysWhatToCorrect(string route, string body, string expected)
    {
        await using var host = await OutboundScopeTests.GatewayHost.Start("all");
        using var http = host.Client("host-key");
        http.DefaultRequestHeaders.Add("X-KSeF-NIP", "1111111111");
        using var response = await http.PostAsync("/ksef/" + route, new StringContent(body));
        var error = (string?)JsonNode.Parse(await response.Content.ReadAsStringAsync())!["error"];
        Assert.Equal((400, true), ((int)response.StatusCode, error!.Contains(expected)));
    }

    // The complete body, no body, and the body with each value emptied.
    private static IEnumerable<string> Bodies(EndpointMetadata endpoint)
    {
        JsonObject Full() => new(endpoint.BusinessParameters.Select(p => KeyValuePair.Create(p.Name!,
            JsonSerializer.SerializeToNode(RouteExamplesTests.Fill(p.ParameterType), p.ParameterType, Options))));
        yield return Full().ToJsonString();
        yield return "{}";
        foreach (var (name, value) in Full())
        {
            yield return With(body => body[name] = Empty(value));
            foreach (var (field, inner) in value as JsonObject ?? [])
            {
                yield return With(body => body[name]![field] = null);
                yield return With(body => body[name]![field] = Empty(inner));
            }
        }

        string With(Action<JsonObject> change)
        {
            var body = Full();
            change(body);
            return body.ToJsonString();
        }
    }

    private static JsonNode? Empty(JsonNode? value) => value switch
    {
        JsonArray => new JsonArray(),
        JsonObject => new JsonObject(),
        null => new JsonObject(),
        _ => value.GetValueKind() == JsonValueKind.String ? "" : null
    };
}
