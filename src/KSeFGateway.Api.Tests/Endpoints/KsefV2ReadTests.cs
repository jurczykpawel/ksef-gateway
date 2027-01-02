using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using GatewayHost = KSeFGateway.Api.Tests.Endpoints.OutboundScopeTests.GatewayHost;

namespace KSeFGateway.Api.Tests.Endpoints;

/// <summary>The /ksef/v2 read routes and route selection against a local TLS stub standing in for KSeF.</summary>
public class KsefV2ReadTests
{
    private const string Number = "1111111111-20260101-ABCDEF-123456-7A";
    private const string Metadata = "/ksef/v2/invoices/query/metadata";
    private const string Invoice = "/ksef/v2/invoices/ksef/" + Number;

    internal sealed record Call(string Line, byte[] Body, Dictionary<string, string> Headers);

    internal static ConcurrentQueue<Call> Answer(GatewayHost host, Func<int, (int Status, string Type, byte[] Body)> reply,
        Action<HttpResponse>? headers = null)
    {
        var calls = new ConcurrentQueue<Call>();
        host.Respond = async context =>
        {
            using var body = new MemoryStream();
            await context.Request.Body.CopyToAsync(body);
            calls.Enqueue(new($"{context.Request.Method} {context.Request.Path}{context.Request.QueryString}", body.ToArray(),
                context.Request.Headers.ToDictionary(h => h.Key, h => h.Value.ToString(), StringComparer.OrdinalIgnoreCase)));
            var answer = reply(calls.Count);
            context.Response.StatusCode = answer.Status;
            context.Response.ContentType = answer.Type;
            headers?.Invoke(context.Response);
            await context.Response.Body.WriteAsync(answer.Body);
        };
        return calls;
    }

    internal static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);
    internal static (int, string, byte[]) Ok(int _) => (200, "application/json", Bytes("{}"));

    [Fact]
    public async Task MetadataQuery_PassesBothWaysByteForByte()
    {
        await using var host = await GatewayHost.Start();
        var sent = Bytes("{ \"subjectType\":\"Subject2\",\r\n  \"fieldUnknownToSdk\": 1.50 }");
        var answer = Bytes("{\"hasMore\":false,  \"fieldUnknownToSdk\":\"zażółć\",\"invoices\":[]}\n");
        var calls = Answer(host, _ => (200, "application/json; charset=utf-8", answer),
            response => response.Headers["x-continuation-token"] = "next-page");
        using var http = host.Client("host-key");
        using var request = new HttpRequestMessage(HttpMethod.Post, Metadata + "?pageSize=50&sortOrder=Asc")
        {
            Content = new ByteArrayContent(sent)
        };
        request.Content.Headers.TryAddWithoutValidation("Content-Type", "application/json");
        foreach (var (name, value) in new[] { ("Accept", "application/json"), ("x-continuation-token", "page-2"),
            ("X-Error-Format", "problem-details"), ("X-KSeF-NIP", "2222222222"), ("X-Trusted-Proxy-Secret", "proxy"), ("Authorization", "Bearer callers-own") })
            request.Headers.Add(name, value);

        using var response = await http.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(answer, await response.Content.ReadAsByteArrayAsync());
        Assert.Equal("application/json; charset=utf-8", response.Content.Headers.ContentType!.ToString());
        Assert.Equal("next-page", Assert.Single(response.Headers.GetValues("x-continuation-token")));
        var call = Assert.Single(calls);
        Assert.Equal("POST /v2/invoices/query/metadata?pageSize=50&sortOrder=Asc", call.Line);
        Assert.Equal(sent, call.Body);
        Assert.Equal("application/json", call.Headers["Content-Type"]);
        Assert.Equal("application/json", call.Headers["Accept"]);
        Assert.Equal("page-2", call.Headers["x-continuation-token"]);
        Assert.Equal("problem-details", call.Headers["X-Error-Format"]);
        Assert.Equal("Bearer access-2222222222-1", call.Headers["Authorization"]);
        foreach (var own in new[] { "X-Api-Key", "X-KSeF-NIP", "X-Trusted-Proxy-Secret" })
            Assert.False(call.Headers.ContainsKey(own), own);
    }

    [Fact]
    public async Task InvoiceXml_IsReturnedByteForByte()
    {
        await using var host = await GatewayHost.Start();
        byte[] xml = [0xEF, 0xBB, 0xBF, .. Bytes("<Faktura>\r\n  <NieznanePole>ą</NieznanePole>\r\n</Faktura>")];
        var calls = Answer(host, _ => (200, "application/xml", xml));
        using var http = host.Client("host-key");
        using var response = await http.GetAsync(Invoice);
        Assert.Equal(xml, await response.Content.ReadAsByteArrayAsync());
        Assert.Equal("application/xml", response.Content.Headers.ContentType!.ToString());
        Assert.Equal($"GET /v2/invoices/ksef/{Number}", Assert.Single(calls).Line);
    }

    [Fact]
    public async Task HeadersOfTheContract_AreReturned()
    {
        using var contract = JsonDocument.Parse(File.ReadAllText(Path.Combine(DocsRoot(), "vendor", "ksef-openapi", "open-api.json")));
        var names = contract.RootElement.GetProperty("paths").EnumerateObject()
            .SelectMany(path => path.Value.EnumerateObject())
            .SelectMany(operation => operation.Value.GetProperty("responses").EnumerateObject())
            .SelectMany(response => response.Value.TryGetProperty("headers", out var headers)
                ? headers.EnumerateObject().Select(h => h.Name) : [])
            .Distinct().ToArray();
        Assert.Contains("x-ms-meta-hash", names);
        await using var host = await GatewayHost.Start();
        Answer(host, Ok, response =>
        {
            foreach (var name in names) response.Headers[name] = "v-" + name;
            response.Headers["Set-Cookie"] = "a=b";
        });
        using var http = host.Client("host-key");
        using var response = await http.GetAsync(Invoice);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.All(names, name => Assert.Equal("v-" + name, response.Headers.NonValidated[name].ToString()));
        Assert.False(response.Headers.Contains("Set-Cookie"));
    }

    [Theory]
    [InlineData(400, null)]
    [InlineData(429, "17")]
    [InlineData(429, "017")]
    [InlineData(500, null)]
    public async Task KsefError_KeepsStatusBodyAndRetryAfter(int status, string? retryAfter)
    {
        await using var host = await GatewayHost.Start();
        var body = Bytes("{\"exception\":{\"exceptionDetailList\":[{\"exceptionCode\":21001}]}}");
        Answer(host, _ => (status, "application/problem+json", body), response =>
        {
            if (retryAfter is not null) response.Headers.RetryAfter = retryAfter;
        });
        using var http = host.Client("host-key");
        using var response = await http.GetAsync(Invoice);
        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal(body, await response.Content.ReadAsByteArrayAsync());
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType!.ToString());
        Assert.Equal(retryAfter, response.Headers.NonValidated.TryGetValues("Retry-After", out var sent) ? sent.ToString() : null);
    }

    [Fact]
    public async Task LimitReachedOnCurrentRoute_AlsoBlocksV2()
    {
        await using var host = await GatewayHost.Start();
        var calls = Answer(host, _ => (429, "application/json", Bytes("{}")), r => r.Headers.RetryAfter = "60");
        using var http = host.Client("host-key");
        using var current = await http.GetAsync("/ksef/invoice/" + Number);
        var before = calls.Count;
        using var response = await http.GetAsync(Invoice);
        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Contains("KSeF rate limit exceeded", await response.Content.ReadAsStringAsync());
        Assert.NotNull(response.Headers.RetryAfter);
        Assert.Equal(before, calls.Count);
    }

    [Fact]
    public async Task ClientKey_ReadsOwnNipWithSafeOperationsOnly()
    {
        await using var host = await GatewayHost.Start("all");
        Answer(host, Ok);
        using var client = host.Client("key-a");
        using var admin = host.Client("host-key");
        using var own = await client.GetAsync(Invoice);
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        client.DefaultRequestHeaders.Add("X-KSeF-NIP", "2222222222");
        using var foreign = await client.GetAsync(Invoice);
        Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);
        client.DefaultRequestHeaders.Remove("X-KSeF-NIP");
        using var unsafeForClient = await client.GetAsync("/ksef/v2/tokens");
        Assert.Equal(HttpStatusCode.NotFound, unsafeForClient.StatusCode);
        using var unsafeForAdmin = await admin.GetAsync("/ksef/v2/tokens");
        Assert.Equal(HttpStatusCode.OK, unsafeForAdmin.StatusCode);
    }

    [Theory]
    [InlineData(1, HttpStatusCode.OK)]
    [InlineData(2, HttpStatusCode.BadGateway)]
    public async Task RejectedToken_LogsInAndRepeatsOnce(int rejections, HttpStatusCode expected)
    {
        await using var host = await GatewayHost.Start();
        var calls = Answer(host, n => (n <= rejections ? 401 : 200, "application/json", Bytes("{}")));
        using var http = host.Client("host-key");
        using var response = await http.PostAsync(Metadata, new StringContent("{\"a\":1}"));
        Assert.Equal(expected, response.StatusCode);
        Assert.Equal(["Bearer access-1111111111-1", "Bearer access-1111111111-2"], calls.Select(c => c.Headers["Authorization"]));
        Assert.All(calls, c => Assert.Equal(Bytes("{\"a\":1}"), c.Body));
        Assert.Equal(2, host.Logins);
    }

    [Theory]
    [InlineData("/security/public-key-certificates")]
    [InlineData("/peppol/query?pageSize=10")]
    public async Task OperationWithoutSecurity_NeedsNoLogin(string path)
    {
        await using var host = await GatewayHost.Start("all");
        var calls = Answer(host, Ok);
        using var http = host.Client("host-key");
        using var response = await http.GetAsync("/ksef/v2" + path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var call = Assert.Single(calls);
        Assert.Equal("GET /v2" + path, call.Line);
        Assert.False(call.Headers.ContainsKey("Authorization"));
        Assert.Equal(0, host.Logins);
    }

    [Theory]
    [InlineData("/ksef/v2/invoices/ksef/..%2Ftokens", "letters, digits and hyphens")]
    [InlineData("/ksef/v2/sessions/a%3Fb", "letters, digits and hyphens")]
    [InlineData("/ksef/v2/sessions?sessionType=Online&pagesize=10", "'pagesize'")]
    [InlineData(Invoice + "?format=pdf", "'format'")]
    [InlineData("/ksef/v2/sessions?sessionType=Online&pagesize=20&pageSize=50", "'pagesize'")]
    [InlineData("/ksef/v2/sessions?sessionType=Online&pageSize=50&pagesize=20", "'pagesize'")]
    public async Task UnexpectedInput_Returns400WithoutConnection(string path, string reason)
    {
        await using var host = await GatewayHost.Start();
        using var http = host.Client("host-key");
        using var response = await http.GetAsync(path);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.False(JsonDocument.Parse(body).RootElement.GetProperty("success").GetBoolean());
        Assert.Contains(reason, JsonDocument.Parse(body).RootElement.GetProperty("error").GetString());
        Assert.Empty(host.Connections);
        Assert.Equal(0, host.Logins);
    }

    [Fact]
    public async Task RepeatedAndPercentEncodedParameterNames_ArePassed()
    {
        await using var host = await GatewayHost.Start();
        var calls = Answer(host, Ok);
        var context = await host.Server.SendAsync(request =>
        {
            request.Request.Method = "GET";
            request.Request.Path = "/ksef/v2/sessions";
            request.Request.QueryString = new QueryString("?sessionType=Online&statuses=InProgress&statuses=Failed&page%53ize=50");
            request.Request.Headers["X-Api-Key"] = "host-key";
        });
        Assert.Equal(200, context.Response.StatusCode);
        Assert.Contains("statuses=InProgress&statuses=Failed", Assert.Single(calls).Line);
    }

    [Theory]
    [InlineData("x-continuation-token")]
    [InlineData("Accept")]
    [InlineData("X-Error-Format")]
    public async Task HeaderOutsideAscii_Returns400WithoutConnection(string name)
    {
        await using var host = await GatewayHost.Start();
        var context = await host.Server.SendAsync(request =>
        {
            request.Request.Method = "GET";
            request.Request.Path = Invoice;
            request.Request.Headers["X-Api-Key"] = "host-key";
            request.Request.Headers[name] = "\u0105";
        });
        Assert.Equal(400, context.Response.StatusCode);
        Assert.Contains(name, await new StreamReader(context.Response.Body).ReadToEndAsync());
        Assert.Empty(host.Connections);
    }

    [Theory]
    [InlineData("safe", "Pobieranie faktur|Status wysyłki i UPO|Wysyłka interaktywna|Wysyłka wsadowa|Certyfikaty klucza publicznego")]
    [InlineData("invoice-download", "Pobieranie faktur|Certyfikaty klucza publicznego")]
    [InlineData("online-session", "Wysyłka interaktywna|Certyfikaty klucza publicznego")]
    [InlineData("batch-session", "Wysyłka wsadowa|Certyfikaty klucza publicznego")]
    [InlineData("grant-permission,revoke-permission", "Nadawanie uprawnień|Odbieranie uprawnień")]
    [InlineData("invoice-download/get-invoice", "")]
    [InlineData("all", null)]
    [InlineData("peppol", "Usługi Peppol")]
    [InlineData("peppol/query-peppol-providers", "")]
    [InlineData("permission-operation/get-attachment-permission-status,permission-operation/operations-status", "")]
    [InlineData(" peppol , invoice-download/get-invoice", "Usługi Peppol")]
    public async Task ExposedRoutes_AreTheSelectedOperationsOfTheContract(string selection, string? tags)
    {
        await using var host = await GatewayHost.Start(selection);
        using var http = host.Client("host-key");
        var mapped = host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.StartsWith("/ksef/v2/", StringComparison.Ordinal))
            .Select(e => $"{e.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Single()} {e.RoutePattern.RawText![8..]}");

        var file = Path.Combine(DocsRoot(), "vendor", "ksef-openapi", "open-api.json");
        using var contract = JsonDocument.Parse(File.ReadAllText(file));
        var expected = from path in contract.RootElement.GetProperty("paths").EnumerateObject()
                       from operation in path.Value.EnumerateObject()
                       let method = operation.Name.ToUpperInvariant()
                       where !path.Name.StartsWith("/testdata/")
                           && operation.Value.GetProperty("tags")[0].GetString() != "Uzyskiwanie dostępu"
                       where tags is null || tags.Split('|').Contains(operation.Value.GetProperty("tags")[0].GetString())
                       select $"{method} {path.Name}";

        Assert.Equal(expected.Order(), mapped.Order());
    }

    internal static string DocsRoot()
    {
        if (Directory.Exists("/repo")) return "/repo";
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
            if (Directory.Exists(Path.Combine(directory.FullName, "vendor"))) return directory.FullName;
        throw new DirectoryNotFoundException("vendor/ksef-openapi is required");
    }
}
