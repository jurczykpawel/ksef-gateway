using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using KSeFGateway.Api.Discovery;
using KSeFGateway.Api.Endpoints;
using KSeFGateway.Api.Middleware;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using static KSeFGateway.Api.Tests.Endpoints.KsefV2ReadTests;
using static KSeFGateway.Api.Tests.Endpoints.KsefV2WriteTests;
using GatewayHost = KSeFGateway.Api.Tests.Endpoints.OutboundScopeTests.GatewayHost;

namespace KSeFGateway.Api.Tests.Endpoints;

/// <summary>Writes and the remaining operations of /ksef/v2 against a local TLS stub standing in for KSeF.</summary>
public class KsefV2WriteTests
{
    private const string Open = "/ksef/v2/sessions/online";
    internal const string Send = Open + "/20260101-SO-1/invoices";
    internal const string Close = Open + "/20260101-SO-1/close";
    internal const string Revoke = "/ksef/v2/tokens/20260101-EC-1"; // DELETE
    private const string PublicKeys = "/ksef/v2/security/public-key-certificates";

    internal static StringContent Json(string text) => new(text, System.Text.Encoding.UTF8, "application/json");

    internal static async Task<JsonElement> Body(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    private static IEnumerable<(string Method, string Path, string Tag)> Contract()
    {
        using var contract = JsonDocument.Parse(File.ReadAllText(Path.Combine(DocsRoot(), "vendor", "ksef-openapi", "open-api.json")));
        return (from path in contract.RootElement.GetProperty("paths").EnumerateObject()
                from operation in path.Value.EnumerateObject()
                select (operation.Name.ToUpperInvariant(), path.Name, operation.Value.GetProperty("tags")[0].GetString()!)).ToArray();
    }

    [Fact]
    public async Task EveryOperationOfTheContract_IsDecided()
    {
        await using var host = await GatewayHost.Start("all");
        using var http = host.Client("host-key");
        var mapped = host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.StartsWith("/ksef/v2/", StringComparison.Ordinal))
            .Select(e => $"{e.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Single()} {e.RoutePattern.RawText![8..]}")
            .ToHashSet();
        var groups = KsefOperations.Select("all").ToDictionary(o => $"{o.Method} {o.Path}", o => o.Group ?? "all");
        var actual = Contract().Select(o => $"{o.Method} {o.Path}")
            .Select(o => $"{o} {(mapped.Contains(o) ? groups[o] : "left out")}").ToArray();
        var approved = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Endpoints", "ksef-operations.approved.txt"));

        var undecided = actual.Except(approved).Select(line => "gateway: " + line)
            .Concat(approved.Except(actual).Select(line => "approved file: " + line)).ToArray();
        Assert.True(undecided.Length == 0, "Decide about these operations and update Endpoints/ksef-operations.approved.txt:\n"
            + string.Join('\n', undecided));
        Assert.Equal(mapped.Count, actual.Count(line => !line.EndsWith(" left out", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task InteractiveSession_PassesBothWaysByteForByte()
    {
        await using var host = await GatewayHost.Start();
        byte[] answer = Bytes("{ \"referenceNumber\":\"20260101-SO-1\",  \"fieldUnknownToSdk\":\"zażółć\" }\n"), none = [];
        (int Status, byte[] Body)[] steps = [(200, answer), (201, answer), (202, answer), (204, none), (200, Bytes("<UPO/>"))];
        var calls = Answer(host, n => (steps[n - 1].Status, "application/json", steps[n - 1].Body));
        using var http = host.Client("host-key");
        var sent = Bytes("{ \"encryptedInvoiceContent\": \"AAAA\",\r\n  \"fieldUnknownToSdk\": 1.50 }");
        (HttpMethod Method, string Url, byte[]? Body)[] requests =
        [
            (HttpMethod.Get, PublicKeys, null), (HttpMethod.Post, Open, sent), (HttpMethod.Post, Send, sent),
            (HttpMethod.Post, Close, null), (HttpMethod.Get, "/ksef/v2/sessions/20260101-SO-1/upo/UPO-1", null)
        ];

        foreach (var (step, i) in requests.Select((r, i) => (r, i)))
        {
            using var request = new HttpRequestMessage(step.Method, step.Url);
            if (step.Body is not null)
            {
                request.Content = new ByteArrayContent(step.Body);
                request.Content.Headers.TryAddWithoutValidation("Content-Type", "application/json");
                request.Headers.Add("X-KSeF-Feature", "upo-v4-3");
            }
            using var response = await http.SendAsync(request);
            Assert.Equal(steps[i].Status, (int)response.StatusCode);
            Assert.Equal(steps[i].Body, await response.Content.ReadAsByteArrayAsync());
        }

        var received = calls.ToArray();
        Assert.Equal(requests.Select(r => $"{r.Method} {r.Url[5..]}"), received.Select(c => c.Line));
        foreach (var call in received[1..3])
        {
            Assert.Equal(sent, call.Body);
            Assert.Equal("application/json", call.Headers["Content-Type"]);
            Assert.Equal("upo-v4-3", call.Headers["X-KSeF-Feature"]);
            Assert.Equal("Bearer access-1111111111-1", call.Headers["Authorization"]);
        }
        Assert.Empty(received[3].Body);
        Assert.False(received[0].Headers.ContainsKey("Authorization"));
    }

    [Fact]
    public async Task Delete_ReturnsNoContent()
    {
        await using var host = await GatewayHost.Start("all");
        var calls = Answer(host, _ => (204, "application/json", []));
        using var http = host.Client("host-key");
        using var response = await http.DeleteAsync("/ksef/v2/tokens/20260101-EC-1");
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
        Assert.Equal("DELETE /v2/tokens/20260101-EC-1", Assert.Single(calls).Line);
    }

    [Fact]
    public async Task FeatureHeaderOutsideAscii_Returns400WithoutConnection()
    {
        await using var host = await GatewayHost.Start();
        var context = await host.Server.SendAsync(request =>
        {
            request.Request.Method = "POST";
            request.Request.Path = Open;
            request.Request.Headers["X-Api-Key"] = "host-key";
            request.Request.Headers["X-KSeF-Feature"] = "\u0105";
        });
        Assert.Equal(400, context.Response.StatusCode);
        Assert.Empty(host.Connections);
    }

    [Theory]
    [InlineData(Send)]
    [InlineData(Close)]
    public async Task WriteWithRejectedToken_IsSentOnce(string path)
    {
        await using var host = await GatewayHost.Start();
        var calls = Answer(host, n => (n == 1 ? 401 : 200, "application/json", Bytes("{}")));
        using var http = host.Client("host-key");
        using var response = await http.PostAsync(path, path == Send ? Json("{}") : null);
        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Single(calls);
        using var next = await http.PostAsync(path, null);
        Assert.Equal(HttpStatusCode.OK, next.StatusCode);
        Assert.Equal("Bearer access-1111111111-2", calls.Last().Headers["Authorization"]);
    }

    [Fact]
    public async Task WriteWithoutConnection_IsReportedAsUnreachable()
    {
        await using var host = await GatewayHost.Start();
        await host.StopKsef();
        using var http = host.Client("host-key");
        using var response = await http.PostAsync(Send, Json("{}"));
        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        var body = await Body(response);
        Assert.Equal("KSeF is unreachable", body.GetProperty("error").GetString());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("data").ValueKind);
    }

    [Theory]
    [InlineData(400, null)]
    [InlineData(429, "17")]
    [InlineData(503, "9")]
    public async Task KsefErrorOnWrite_KeepsStatusBodyAndRetryAfter(int status, string? retryAfter)
    {
        await using var host = await GatewayHost.Start();
        var body = Bytes("{\"exception\":{\"exceptionDetailList\":[{\"exceptionCode\":21001}]}}");
        var calls = Answer(host, _ => (status, "application/problem+json", body), response =>
        {
            if (retryAfter is not null) response.Headers.RetryAfter = retryAfter;
        });
        using var http = host.Client("host-key");
        using var response = await http.PostAsync(Send, Json("{}"));
        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal(body, await response.Content.ReadAsByteArrayAsync());
        Assert.Equal(retryAfter, response.Headers.NonValidated.TryGetValues("Retry-After", out var sent) ? sent.ToString() : null);
        Assert.Single(calls);
    }

    [Fact]
    public async Task SessionOpenLimit_IsSharedWithSdkRoute()
    {
        await using var host = await GatewayHost.Start();
        var calls = Answer(host, _ => (429, "application/json", Bytes("{}")), r => r.Headers.RetryAfter = "60");
        using var http = host.Client("host-key");
        using var first = await http.PostAsync(Open, Json("{}"));
        Assert.Equal(HttpStatusCode.TooManyRequests, first.StatusCode);
        Assert.Equal("{}", await first.Content.ReadAsStringAsync());
        using var current = await http.PostAsync("/ksef/online-session/open-online-session", Json("{\"requestPayload\":{}}"));
        Assert.Equal(HttpStatusCode.TooManyRequests, current.StatusCode);
        Assert.Contains("KSeF rate limit exceeded", await current.Content.ReadAsStringAsync());
        Assert.Single(calls);
    }

    [Fact]
    public async Task ClientKey_SendsForOwnNipWithoutAdministration()
    {
        await using var host = await GatewayHost.Start("all");
        Answer(host, Ok);
        using var client = host.Client("key-a");
        foreach (var path in new[] { Open, Send, Close, "/ksef/v2/sessions/batch", "/ksef/v2/invoices/exports" })
        {
            using var sent = await client.PostAsync(path, Json("{}"));
            Assert.Equal(HttpStatusCode.OK, sent.StatusCode);
        }
        using var key = await client.GetAsync(PublicKeys);
        Assert.Equal(HttpStatusCode.OK, key.StatusCode);
        foreach (var path in new[] { "/ksef/v2/tokens", "/ksef/v2/permissions/persons/grants" })
        {
            using var hidden = await client.PostAsync(path, Json("{}"));
            Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        }
        client.DefaultRequestHeaders.Add("X-KSeF-NIP", "2222222222");
        using var foreign = await client.PostAsync(Open, Json("{}"));
        Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);
    }

    [Fact]
    public void ReferenceInPath_DoesNotCreateItsOwnLimit()
    {
        static EndpointRateLimit Limit(string path, string value) =>
            KsefRateLimits.GetLimit(System.Text.RegularExpressions.Regex.Replace(path, @"\{\w+\}", value));
        var paths = Contract().Select(o => o.Path).Where(path => path.Contains('{')).Distinct().ToArray();
        Assert.NotEmpty(paths);
        Assert.All(paths, path => Assert.Equal(Limit(path, "first-1"), Limit(path, "second-2")));
        Assert.NotEqual(KsefRateLimits.GetLimit("tokens/rev2"), KsefRateLimits.GetLimit("tokens/first-1"));
        Assert.NotEqual(KsefRateLimits.GetLimit("internal-ids/query"), KsefRateLimits.GetLimit("internal-ids/first-1"));
    }
}

/// <summary>Connections lost during a write. A class of its own, so that it runs in parallel with the rest.</summary>
public class KsefV2BrokenWriteTests
{
    public static TheoryData<string, string, bool> Breaks()
    {
        var data = new TheoryData<string, string, bool>();
        foreach (var path in new[] { Send, Close, Revoke })
            foreach (var fault in new[] { "dropped", "closed", "cut off", "timeout" })
                foreach (var reused in new[] { false, true })
                    data.Add(path, fault, reused);
        return data;
    }

    [Theory]
    [MemberData(nameof(Breaks))]
    public async Task BrokenWrite_IsSentOnceAndReportedUnknown(string path, string fault, bool reused)
    {
        await using var host = await GatewayHost.Start("all", withHostedServices: services =>
        {
            services.RemoveAll<IHostedService>();
            if (fault == "timeout")
                services.AddHttpClient(KsefV2Endpoints.ClientName, client => client.Timeout = TimeSpan.FromSeconds(1));
        });
        var writes = 0;
        host.Respond = async context =>
        {
            if (context.Request.Method == "GET") { await context.Response.WriteAsync("{}"); return; }
            await context.Request.Body.CopyToAsync(Stream.Null);
            Interlocked.Increment(ref writes);
            if (fault == "timeout") { await Task.Delay(TimeSpan.FromSeconds(3), context.RequestAborted); return; }
            if (fault == "cut off")
            {
                context.Response.StatusCode = 202;
                context.Response.ContentLength = 100;
                await context.Response.WriteAsync("{\"refer");
                await context.Response.Body.FlushAsync();
                await Task.Delay(100);
            }
            if (fault == "closed") // an orderly close, after which HttpClient repeats a request without content
            {
                context.Features.Get<IConnectionSocketFeature>()!.Socket.Shutdown(SocketShutdown.Send);
                await Task.Delay(200);
            }
            context.Abort();
        };
        using var http = host.Client("host-key");
        if (reused)
        {
            using var read = await http.GetAsync("/ksef/v2/sessions/20260101-SO-1");
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        }

        using var response = path == Revoke ? await http.DeleteAsync(path) : await http.PostAsync(path, path == Send ? Json("{}") : null);

        Assert.Equal(fault == "timeout" ? HttpStatusCode.GatewayTimeout : HttpStatusCode.BadGateway, response.StatusCode);
        var body = await Body(response);
        Assert.Equal("unknown", body.GetProperty("data").GetProperty("status").GetString());
        Assert.Contains("before repeating", body.GetProperty("error").GetString());
        Assert.Equal(1, writes);
        Assert.Single(host.Connections);
    }
}
