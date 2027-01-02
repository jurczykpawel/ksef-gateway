using System.Net;
using System.Text;
using System.Text.Json;
using KSeF.Client.Core.Exceptions;
using KSeF.Client.Core.Interfaces.Clients;
using KSeF.Client.Core.Interfaces.Services;
using KSeF.Client.Core.Models.Authorization;
using KSeF.Client.Core.Models.Invoices;
using KSeF.Client.Core.Models.Sessions;
using KSeF.Client.Core.Models.Sessions.OnlineSession;
using KSeFGateway.Api.Auth;
using KSeFGateway.Api.Discovery;
using KSeFGateway.Api.Endpoints;
using KSeFGateway.Api.Licensing;
using KSeFGateway.Api.Middleware;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace KSeFGateway.Api.Tests;

public class TransientFailureTests
{
    private const string Nip = "1111111111", Number = "2222222222-20261024-ABCDEFGHIJKL-AB";
    private const string Invoice = "<Faktura><Podmiot1><NIP>1111111111</NIP></Podmiot1></Faktura>";

    private static KsefApiException Rejected() => new("expired", HttpStatusCode.Unauthorized);

    public static TheoryData<string> Reads => new()
    {
        $"/ksef/invoice/{Number}", $"/ksef/invoice/{Number}/pdf", "/ksef/invoices/received",
        "/ksef/invoices/issued", "/ksef/invoices/received/new"
    };

    [Theory]
    [MemberData(nameof(Reads))]
    public async Task RejectedToken_ReadLogsInOnceAndRepeats(string path)
    {
        await using var host = await Host.Create();
        var tokens = new List<string>();
        host.SetupRead(token => { tokens.Add(token); return tokens.Count == 1 ? Rejected() : null; });
        using var response = await host.Http.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["access-1", "access-2"], tokens);
        Assert.Equal(2, host.Pool.Logins);
    }

    [Theory]
    [MemberData(nameof(Reads))]
    public async Task RejectedTwice_ReadReturns502AfterOneNewLogin(string path)
    {
        await using var host = await Host.Create();
        var reads = 0;
        host.SetupRead(_ => { reads++; return Rejected(); });
        using var response = await host.Http.GetAsync(path);
        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Equal(2, reads);
        Assert.Equal(2, host.Pool.Logins);
    }

    [Fact]
    public async Task RejectedToken_SendIsNotRepeatedAndNextRequestLogsIn()
    {
        await using var host = await Host.Create();
        host.Sdk.Setup(x => x.OpenOnlineSessionAsync(It.IsAny<OpenOnlineSessionRequest>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new OpenOnlineSessionResponse { ReferenceNumber = "session" });
        host.Sdk.Setup(x => x.SendOnlineSessionInvoiceAsync(It.IsAny<SendInvoiceRequest>(), "session", It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(Rejected());
        using var response = await host.Http.PostAsync("/ksef/send", new StringContent(Invoice, Encoding.UTF8, "application/xml"));
        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        host.Sdk.Verify(x => x.SendOnlineSessionInvoiceAsync(It.IsAny<SendInvoiceRequest>(), "session", "access-1", It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal("access-2", await host.Pool.GetAccessTokenAsync(Nip));
    }

    [Fact]
    public async Task RejectedTokenWhileReadingSendStatus_ReturnsUnknownAndNextRequestLogsIn()
    {
        await using var host = await Host.Create();
        host.Sdk.Setup(x => x.OpenOnlineSessionAsync(It.IsAny<OpenOnlineSessionRequest>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new OpenOnlineSessionResponse { ReferenceNumber = "session" });
        host.Sdk.Setup(x => x.SendOnlineSessionInvoiceAsync(It.IsAny<SendInvoiceRequest>(), "session", It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SendInvoiceResponse { ReferenceNumber = "invoice" });
        host.Sdk.Setup(x => x.GetSessionInvoiceAsync("session", "invoice", "access-1", It.IsAny<CancellationToken>()))
            .ThrowsAsync(Rejected());
        using var response = await host.Http.PostAsync("/ksef/send", new StringContent(Invoice, Encoding.UTF8, "application/xml"));
        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        var data = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("data");
        Assert.Equal("unknown", data.GetProperty("status").GetString());
        Assert.Equal("invoice", data.GetProperty("invoiceReferenceNumber").GetString());
        Assert.Equal("access-2", await host.Pool.GetAccessTokenAsync(Nip));
    }

    [Fact]
    public async Task RejectedTokenWhileClosingSession_KeepsResultAndNextRequestLogsIn()
    {
        await using var host = await Host.Create();
        host.Sdk.Setup(x => x.OpenOnlineSessionAsync(It.IsAny<OpenOnlineSessionRequest>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new OpenOnlineSessionResponse { ReferenceNumber = "session" });
        host.Sdk.Setup(x => x.SendOnlineSessionInvoiceAsync(It.IsAny<SendInvoiceRequest>(), "session", It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SendInvoiceResponse { ReferenceNumber = "invoice" });
        host.Sdk.Setup(x => x.GetSessionInvoiceAsync("session", "invoice", "access-1", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SessionInvoice { Status = new() { Code = 200 }, KsefNumber = Number });
        host.Sdk.Setup(x => x.CloseOnlineSessionAsync("session", "access-1", It.IsAny<CancellationToken>()))
            .ThrowsAsync(Rejected());
        using var response = await host.Http.PostAsync("/ksef/send", new StringContent(Invoice, Encoding.UTF8, "application/xml"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("access-2", await host.Pool.GetAccessTokenAsync(Nip));
    }

    [Fact]
    public async Task RejectedToken_SdkRouteIsNotRepeatedAndNextRequestLogsIn()
    {
        await using var host = await Host.Create();
        var reads = 0;
        host.SetupRead(_ => { reads++; return Rejected(); });
        var route = SdkReflector.DiscoverEndpoints().Single(e => e.MethodName == "get-invoice").Route;
        using var response = await host.Http.PostAsync(route,
            new StringContent(JsonSerializer.Serialize(new { ksefNumber = Number }), Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Equal(1, reads);
        Assert.Equal("access-2", await host.Pool.GetAccessTokenAsync(Nip));
    }

    [Fact]
    public Task KsefConnectionFailure_Returns502() => Failure(
        new HttpRequestException("refused https://internal.invalid"), null, 502, "KSeF is unreachable");

    // The SDK wraps a response cut off mid-body in InvalidOperationException.
    [Fact]
    public Task KsefResponseCutOff_Returns502() => Failure(
        new InvalidOperationException("[DeserializeAsync] failed", new HttpIOException(HttpRequestError.ResponseEnded)),
        null, 502, "KSeF is unreachable");

    [Fact]
    public Task KsefConnectionResetMidResponse_Returns502() => Failure(
        new InvalidOperationException("[DeserializeAsync] failed", new IOException("reset", new System.Net.Sockets.SocketException(54))),
        null, 502, "KSeF is unreachable");

    [Fact]
    public Task MalformedKsefResponse_Returns500() => Failure(
        new InvalidOperationException("[DeserializeAsync] failed", new HttpIOException(HttpRequestError.InvalidResponse)),
        null, 500, "Internal server error");

    [Fact]
    public Task OtherInvalidOperation_Returns500() => Failure(
        new InvalidOperationException("[DeserializeAsync] failed", new JsonException()), null, 500, "Internal server error");

    [Fact]
    public Task KsefTimeout_Returns504() => Failure(
        new TaskCanceledException("timeout", new TimeoutException()), null, 504, "KSeF request timeout");

    [Fact]
    public Task PdfTimeout_Returns504() => Failure(
        null, new TaskCanceledException("timeout", new TimeoutException()), 504, "PDF service timeout");

    [Fact]
    public Task PdfConnectionFailure_Returns502() => Failure(
        null, new HttpRequestException("refused http://internal.invalid"), 502, "PDF service is unreachable");

    private static async Task Failure(Exception? ksef, Exception? pdf, int status, string description)
    {
        await using var host = await Host.Create(pdf);
        host.SetupRead(_ => ksef);
        using var response = await host.Http.GetAsync($"/ksef/invoice/{Number}/pdf");
        Assert.Equal(status, (int)response.StatusCode);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(description, body.GetProperty("error").GetString());
    }

    private sealed class Host(WebApplication app, Mock<IKSeFClient> sdk) : IAsyncDisposable
    {
        public Mock<IKSeFClient> Sdk => sdk;
        public HttpClient Http { get; } = app.GetTestClient();
        public CountingPool Pool => (CountingPool)app.Services.GetRequiredService<TokenPool>();

        /// <summary>Every read call asks <paramref name="fail"/> with its token; null means success.</summary>
        public void SetupRead(Func<string, Exception?> fail)
        {
            sdk.Setup(x => x.GetInvoiceAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns((string _, string token, CancellationToken _) =>
                    fail(token) is { } error ? Task.FromException<string>(error) : Task.FromResult(Invoice));
            sdk.Setup(x => x.QueryInvoiceMetadataAsync(It.IsAny<InvoiceQueryFilters>(), It.IsAny<string>(), It.IsAny<int?>(),
                    It.IsAny<int?>(), It.IsAny<KSeF.Client.Core.Models.Invoices.SortOrder>(), It.IsAny<CancellationToken>()))
                .Returns((InvoiceQueryFilters _, string token, int? _, int? _, KSeF.Client.Core.Models.Invoices.SortOrder _, CancellationToken _) =>
                    fail(token) is { } error ? Task.FromException<PagedInvoiceResponse>(error)
                        : Task.FromResult(new PagedInvoiceResponse { Invoices = [] }));
        }

        public static async Task<Host> Create(Exception? pdfFailure = null)
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Configuration.Sources.Clear();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["KSEF_CONTEXTS_FILE"] = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json"),
                ["KSEF_NIP"] = Nip, ["KSEF_TOKEN"] = "fake"
            });
            var sdk = new Mock<IKSeFClient>();
            var crypto = new Mock<ICryptographyService>();
            crypto.Setup(c => c.GetEncryptionData()).Returns(() => new() { EncryptionInfo = new() { EncryptedSymmetricKey = "key", InitializationVector = "iv" } });
            crypto.Setup(c => c.EncryptBytesWithAES256(It.IsAny<byte[]>(), It.IsAny<byte[]>(), It.IsAny<byte[]>())).Returns(new byte[] { 1 });
            crypto.Setup(c => c.GetMetaData(It.IsAny<byte[]>())).Returns(() => new() { HashSHA = "hash", FileSize = 1 });
            builder.Services.AddSingleton(KsefEnvironment.Parse("TEST")).AddSingleton(sdk.Object).AddSingleton(crypto.Object);
            builder.Services.AddSingleton(Endpoints.HostRegressionTests.LicensedService(false));
            builder.Services.AddSingleton<ContextProvider>();
            builder.Services.AddSingleton<TokenPool, CountingPool>();
            builder.Services.AddHttpClient().ConfigureHttpClientDefaults(client =>
                client.ConfigurePrimaryHttpMessageHandler(() => new Pdf(pdfFailure)));
            var app = builder.Build();
            app.UseMiddleware<ErrorHandlingMiddleware>();
            app.MapWorkflowEndpoints();
            app.MapInvoiceDownloadEndpoints();
            app.MapDiscoveredEndpoints(SdkReflector.DiscoverEndpoints());
            await app.StartAsync();
            return new Host(app, sdk);
        }

        public ValueTask DisposeAsync() => app.DisposeAsync();
    }

    private sealed class CountingPool(IServiceProvider services, ContextProvider provider)
        : TokenPool(services, provider, NullLogger<TokenPool>.Instance)
    {
        public int Logins;
        protected override Task<AuthenticationOperationStatusResponse> AuthenticateAsync(string nip, CancellationToken ct) =>
            Task.FromResult(JsonSerializer.Deserialize<AuthenticationOperationStatusResponse>(JsonSerializer.Serialize(new
            {
                AccessToken = new { Token = $"access-{Interlocked.Increment(ref Logins)}", ValidUntil = "9999-01-01T00:00:00Z" }
            }))!);
    }

    private sealed class Pdf(Exception? failure) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            failure != null ? Task.FromException<HttpResponseMessage>(failure)
                : Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("%PDF") });
    }
}
