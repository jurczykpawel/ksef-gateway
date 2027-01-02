using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using KSeF.Client.Core.Models.Authorization;
using KSeFGateway.Api.Auth;
using KSeFGateway.Api.Licensing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace KSeFGateway.Api.Tests.Endpoints;

/// <summary>Real application pipeline and SDK; every outbound connection ends in a local TLS stub.</summary>
public class OutboundScopeTests
{
    private const string Api = "api-test.ksef.mf.gov.pl";
    private const string Reference = "20250625-SO-2C3E6C8000-B675CF5D68-07";

    [Theory]
    [InlineData("https://storage.invalid/upo")]
    [InlineData("http://" + Api + "/storage/upo")]
    [InlineData("https://" + Api + ":8443/storage/upo")]
    [InlineData("https://" + Api + ".storage.invalid/upo")]
    [InlineData("https://api.ksef.mf.gov.pl/storage/upo")]
    public async Task OtherAddress_Returns400WithoutConnection(string url)
    {
        await using var host = await GatewayHost.Start();
        using var http = host.Client("key-a");
        await Rejected(await http.PostAsJsonAsync("/ksef/session-status/get-upo", new { uri = url }));
        foreach (var route in new[] { "send-batch-parts", "send-batch-parts-with-stream" })
            await Rejected(await http.PostAsJsonAsync("/ksef/batch-session/" + route, Batch(url)));
        Assert.Empty(host.Connections);
    }

    [Fact]
    public async Task OtherHostHeader_Returns400WithoutConnection()
    {
        await using var host = await GatewayHost.Start();
        using var http = host.Client("key-a");
        await Rejected(await http.PostAsJsonAsync("/ksef/batch-session/send-batch-parts",
            Batch($"https://{Api}/storage/part", new() { ["Host"] = "storage.invalid" })));
        Assert.Empty(host.Connections);
    }

    [Theory]
    [InlineData("/storage/part", "Host", "storage.invalid", null)]
    [InlineData("https://" + Api + "/storage/part", "Host", Api, "storage.invalid")]
    [InlineData("/storage/part", "HOST", "storage.invalid", null)]
    public async Task EveryHostHeader_IsChecked(string url, string name, string value, string? second)
    {
        await using var host = await GatewayHost.Start();
        using var http = host.Client("key-a");
        var headers = new Dictionary<string, string> { [name] = value };
        if (second is not null) headers["host"] = second;
        foreach (var route in new[] { "send-batch-parts", "send-batch-parts-with-stream" })
            await Rejected(await http.PostAsJsonAsync("/ksef/batch-session/" + route, Batch(url, headers)), "KSeF API host");
        Assert.Empty(host.Connections);
    }

    [Theory]
    [InlineData("session-status/get-sessions", """{"sessionType":0,"pageSize":10,"continuationToken":"\u0105"}""", "continuationToken")]
    [InlineData("session-status/get-session-invoices", """{"sessionReferenceNumber":"abc","continuationToken":"\\u0105"}""", "continuationToken")]
    [InlineData("session-status/get-session-failed-invoices", """{"sessionReferenceNumber":"abc","pageSize":10,"continuationToken":"a\\r\\nb"}""", "continuationToken")]
    [InlineData("online-session/open-online-session", """{"requestPayload":{},"feature":"\u0105"}""", "feature")]
    [InlineData("batch-session/open-batch-session", """{"requestPayload":{},"feature":"\u0105"}""", "feature")]
    public async Task HeaderValueOutsideAscii_Returns400WithoutConnection(string route, string json, string field)
    {
        await using var host = await GatewayHost.Start();
        using var http = host.Client("key-a");
        await Rejected(await http.PostAsync("/ksef/" + route, new StringContent(json, Encoding.UTF8, "application/json")), field);
        Assert.Empty(host.Connections);
    }

    [Theory]
    [InlineData("send-batch-parts")]
    [InlineData("send-batch-parts-with-stream")]
    public async Task PartHeaderOutsideAscii_Returns400WithoutConnection(string route)
    {
        await using var host = await GatewayHost.Start();
        using var http = host.Client("key-a");
        await Rejected(await http.PostAsJsonAsync("/ksef/batch-session/" + route,
            Batch($"https://{Api}/storage/part", new() { ["x-note"] = "\u0105" })), "partUploadRequests[].headers");
        Assert.Empty(host.Connections);
    }

    [Fact]
    public async Task StorageOnApiHost_PassesThrough()
    {
        await using var host = await GatewayHost.Start();
        using var http = host.Client("key-a");
        using var upo = await http.PostAsJsonAsync("/ksef/session-status/get-upo", new { uri = $"https://{Api}/storage/upo?sig=a%2Fb" });
        Assert.Equal(HttpStatusCode.OK, upo.StatusCode);
        using var parts = await http.PostAsJsonAsync("/ksef/batch-session/send-batch-parts", Batch($"https://{Api}/storage/part"));
        Assert.Equal(HttpStatusCode.OK, parts.StatusCode);
        Assert.Equal(["GET /storage/upo", "PUT /storage/part"], host.Requests);
    }

    [Theory]
    [InlineData(0)] // connection lost after the part was received
    [InlineData(401)]
    [InlineData(503)]
    public async Task FailedBatchPart_Returns502AndIsSentOnce(int status)
    {
        await using var host = await GatewayHost.Start(respond: context =>
        {
            if (status == 0) context.Abort();
            else context.Response.StatusCode = status;
            return Task.CompletedTask;
        });
        using var http = host.Client("key-a");
        using var response = await http.PostAsJsonAsync("/ksef/batch-session/send-batch-parts", Batch($"https://{Api}/storage/part"));
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.BadGateway, $"{(int)response.StatusCode}: {body}");
        Assert.Contains("KSeF did not confirm every batch part", body);
        Assert.Equal(["PUT /storage/part"], host.Requests);
    }

    [Fact]
    public async Task Redirect_IsNotFollowed()
    {
        await using var host = await GatewayHost.Start();
        using var http = host.Client("key-a");
        using var response = await http.PostAsJsonAsync("/ksef/session-status/get-upo", new { uri = $"https://{Api}/redirect" });
        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Equal([Api], host.Connections);
        Assert.Equal(["GET /redirect"], host.Requests);
    }

    [Theory]
    [InlineData("online-session/close-online-session", """{"sessionReferenceNumber":"../x"}""")]
    [InlineData("online-session/close-online-session", """{"sessionReferenceNumber":"abc\n"}""")]
    [InlineData("batch-session/close-batch-session", """{"batchSessionReferenceNumber":"a/b"}""")]
    [InlineData("session-status/get-session-status", """{"sessionReferenceNumber":""}""")]
    [InlineData("session-status/get-session-invoice", """{"sessionReferenceNumber":"abc","invoiceReferenceNumber":".."}""")]
    [InlineData("session-status/get-session-upo", """{"sessionReferenceNumber":"abc","upoReferenceNumber":"a?b"}""")]
    [InlineData("invoice-download/get-invoice-export-status", """{"referenceNumber":"a%2Fb"}""")]
    [InlineData("session-status/get-sessions", """{"sessionType":0,"pageSize":10,"continuationToken":"","sessionsFilter":{"referenceNumber":"../x"}}""")]
    [InlineData("session-status/get-sessions", """{"sessionType":0,"pageSize":10,"continuationToken":"","sessionsFilter":{"referenceNumber":""}}""")]
    [InlineData("invoice-download/get-invoice", """{"ksefNumber":".."}""")]
    public async Task UnexpectedNumber_Returns400WithoutConnection(string route, string json)
    {
        await using var host = await GatewayHost.Start();
        using var http = host.Client("key-a");
        await Rejected(await http.PostAsync("/ksef/" + route, new StringContent(json, Encoding.UTF8, "application/json")), NumberRule);
        Assert.Empty(host.Connections);
    }

    [Theory]
    [InlineData("/ksef/invoice/a%2Fb")]
    [InlineData("/ksef/invoice/a%3Fb/pdf")]
    public async Task UnexpectedKsefNumberInPath_Returns400WithoutConnection(string path)
    {
        await using var host = await GatewayHost.Start();
        using var http = host.Client("host-key");
        http.DefaultRequestHeaders.Add("X-KSeF-NIP", "1111111111");
        await Rejected(await http.GetAsync(path), NumberRule);
        Assert.Empty(host.Connections);
    }

    [Theory]
    [InlineData("{}", null)]
    [InlineData("""{"referenceNumber":"20250625-SO-2C3E6C8000-B675CF5D68-07"}""", "20250625-SO-2C3E6C8000-B675CF5D68-07")]
    public async Task SessionsFilter_WithValidOrNoReferenceNumber_IsSent(string filter, string? sent)
    {
        await using var host = await GatewayHost.Start();
        using var http = host.Client("key-a");
        using var response = await http.PostAsync("/ksef/session-status/get-sessions", new StringContent(
            $$"""{"sessionType":0,"pageSize":10,"continuationToken":"","sessionsFilter":{{filter}}}""", Encoding.UTF8, "application/json"));
        Assert.Equal(["GET /v2/sessions"], host.Requests);
        Assert.Equal(sent, host.ReferenceNumberQuery);
    }

    [Theory]
    [InlineData("1111111111-20260115-ABCDEF-ABCDEF-AB")]
    [InlineData("1111111111-20260115-ABCDEFABCDEF-AB")]
    public async Task BothKsefNumberFormats_AreSent(string number)
    {
        await using var host = await GatewayHost.Start();
        using var http = host.Client("key-a");
        using var response = await http.GetAsync("/ksef/invoice/" + number);
        Assert.Equal([$"GET /v2/invoices/ksef/{number}"], host.Requests);
    }

    [Fact]
    public async Task ValidReferenceNumber_Works()
    {
        await using var host = await GatewayHost.Start();
        using var http = host.Client("key-a");
        using var response = await http.PostAsJsonAsync("/ksef/online-session/close-online-session", new { sessionReferenceNumber = Reference });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([$"POST /v2/sessions/online/{Reference}/close"], host.Requests);
    }

    [Fact]
    public async Task RejectedRequests_DoNotAffectAnotherClient()
    {
        await using var host = await GatewayHost.Start();
        using var first = host.Client("key-a");
        using var second = host.Client("key-b");
        for (var i = 0; i < 10; i++)
        {
            await Rejected(await first.PostAsJsonAsync("/ksef/session-status/get-upo", new { uri = "https://storage.invalid/upo" }));
            await Rejected(await first.PostAsJsonAsync("/ksef/online-session/close-online-session", new { sessionReferenceNumber = "../x" }));
        }
        using var response = await second.PostAsJsonAsync("/ksef/online-session/close-online-session", new { sessionReferenceNumber = Reference });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    internal static object Batch(string url, Dictionary<string, string>? headers = null) => new
    {
        openBatchSessionResponse = new
        {
            referenceNumber = Reference,
            partUploadRequests = new[] { new { method = "PUT", ordinalNumber = 1, url, headers = headers ?? [] } }
        },
        parts = new[] { new { ordinalNumber = 1, data = "AQID" } }
    };

    private const string NumberRule = "may contain only letters, digits and hyphens";

    private static async Task Rejected(HttpResponseMessage response, string reason = "")
    {
        using (response)
        {
            var body = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{(int)response.StatusCode}: {body}");
            Assert.False(JsonDocument.Parse(body).RootElement.GetProperty("success").GetBoolean());
            Assert.Contains(reason, body);
        }
    }

    internal sealed class GatewayHost : WebApplicationFactory<Program>
    {
        private readonly string path = Path.Combine(Path.GetTempPath(), $"outbound-contexts-{Guid.NewGuid():N}.json");
        private WebApplication stub = null!;
        private int port;
        public ConcurrentQueue<string> Connections { get; } = new();
        public ConcurrentQueue<string> Requests { get; } = new();
        public string? ReferenceNumberQuery { get; private set; }
        public Func<HttpContext, Task>? Respond { get; set; }
        public TimeSpan? HandlerLifetime { get; init; }
        public int Chains;
        public int Logins;
        /// <summary>Keeps the application's background services and applies extra registrations.</summary>
        public Action<IServiceCollection>? WithHostedServices { get; init; }
        private Type pool = typeof(FakePool);
        private string? selection;

        public static async Task<GatewayHost> Start(string? selection = null, TimeSpan? handlerLifetime = null, Type? pool = null,
            Action<IServiceCollection>? withHostedServices = null, Func<HttpContext, Task>? respond = null)
        {
            var host = new GatewayHost { HandlerLifetime = handlerLifetime, selection = selection, WithHostedServices = withHostedServices, Respond = respond };
            if (pool is not null) host.pool = pool;
            using var key = RSA.Create(2048);
            using var created = new CertificateRequest("CN=stub", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
                .CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
            var certificate = X509CertificateLoader.LoadPkcs12(created.Export(X509ContentType.Pkcs12), null);
            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, 0, l => l.UseHttps(certificate)));
            host.stub = builder.Build();
            host.stub.Run(context =>
            {
                host.Requests.Enqueue($"{context.Request.Method} {context.Request.Path}");
                host.ReferenceNumberQuery = context.Request.Query["referenceNumber"];
                if (context.Request.Path == "/redirect") context.Response.Redirect("https://storage.invalid/target");
                return host.Respond?.Invoke(context) ?? Task.CompletedTask;
            });
            await host.stub.StartAsync();
            host.port = new Uri(host.stub.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()).Port;
            return host;
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            static string Key(string value) => "sha256:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
            File.WriteAllText(path, JsonSerializer.Serialize(new[]
            {
                new { nip = "1111111111", token = "secret-a", apiKeys = new[] { Key("key-a") } },
                new { nip = "2222222222", token = "secret-b", apiKeys = new[] { Key("key-b") } }
            }));
            // Program reads the route selection before the host is built.
            builder.UseSetting("KSEF_SDK_ENDPOINTS", selection ?? "safe");
            builder.ConfigureAppConfiguration((_, c) => {
                c.Sources.Clear();
                c.AddInMemoryCollection(new Dictionary<string, string?> {
                    ["GATEWAY_API_KEY"] = "host-key", ["KSEF_ENV"] = "TEST", ["KSEF_CONTEXTS_FILE"] = path
                });
            });
            builder.ConfigureServices(services => {
                if (WithHostedServices is null) services.RemoveAll<IHostedService>();
                services.RemoveAll<LicenseService>();
                services.AddSingleton(_ => HostRegressionTests.LicensedService(true));
                services.RemoveAll<TokenPool>();
                services.AddSingleton(typeof(TokenPool), sp =>
                {
                    var created = ActivatorUtilities.CreateInstance(sp, pool);
                    if (created is FakePool fake) fake.LoggingIn = () => Interlocked.Increment(ref Logins);
                    return created;
                });
                WithHostedServices?.Invoke(services);
                if (HandlerLifetime is { } lifetime)
                    services.ConfigureAll<HttpClientFactoryOptions>(o => o.HandlerLifetime = lifetime);
                services.ConfigureAll<HttpClientFactoryOptions>(o => o.HttpMessageHandlerBuilderActions.Add(handler =>
                {
                    Interlocked.Increment(ref Chains);
                    if (handler.PrimaryHandler is not SocketsHttpHandler transport) return;
                    transport.UseProxy = false;
                    transport.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;
                    transport.ConnectCallback = async (context, ct) =>
                    {
                        Connections.Enqueue(context.DnsEndPoint.Host);
                        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
                        await socket.ConnectAsync(IPAddress.Loopback, port, ct);
                        return new NetworkStream(socket, ownsSocket: true);
                    };
                }));
            });
        }

        /// <summary>From now on a new connection to KSeF is refused.</summary>
        public Task StopKsef() => stub.StopAsync();

        public HttpClient Client(string apiKey)
        {
            var http = CreateClient();
            http.DefaultRequestHeaders.Add("X-Api-Key", apiKey);
            return http;
        }

        public override async ValueTask DisposeAsync()
        {
            await base.DisposeAsync();
            await stub.DisposeAsync();
            File.Delete(path);
        }
    }

    internal class FakePool(IServiceProvider services, ContextProvider provider)
        : TokenPool(services, provider, NullLogger<TokenPool>.Instance,
            httpContextAccessor: services.GetRequiredService<IHttpContextAccessor>())
    {
        /// <summary>Counts logins; the number becomes part of the token.</summary>
        public Func<int>? LoggingIn { get; set; }

        protected override Task<AuthenticationOperationStatusResponse> AuthenticateAsync(string nip, CancellationToken ct) =>
            Task.FromResult(JsonSerializer.Deserialize<AuthenticationOperationStatusResponse>(
                JsonSerializer.Serialize(new { AccessToken = new { Token = $"access-{nip}-{LoggingIn?.Invoke()}", ValidUntil = "9999-01-01T00:00:00Z" } }))!);
    }
}
