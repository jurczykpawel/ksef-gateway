using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using KSeF.Client.Core.Interfaces.Services;
using KSeFGateway.Api.Auth;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using static KSeFGateway.Api.Tests.Endpoints.OutboundScopeTests;

namespace KSeFGateway.Api.Tests.Endpoints;

/// <summary>Start of the real application while KSeF does not serve its public keys.</summary>
public class StartupKeysTests
{
    private const string Invoice = "<Faktura><Podmiot1><NIP>1111111111</NIP></Podmiot1></Faktura>";
    private const string Keys = "/v2/security/public-key-certificates";

    [Theory]
    [InlineData(429)]
    [InlineData(503)]
    [InlineData(0)] // no answer
    public async Task KsefRefusesKeys_GatewayStartsAndRecovers(int failure)
    {
        var ksef = new StubKsef { Failure = failure };
        await using var host = await GatewayHost.Start(pool: typeof(TokenPool),
            withHostedServices: services => services.AddSingleton<TimeProvider>(new FastTime()), respond: ksef.Respond);
        using var http = host.Client("key-a");

        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/health")).StatusCode);
        var address = """{"street":"Street 1","city":"City","country":"PL"}""";
        foreach (var (route, body) in new[]
        {
            ("/ksef/send", Invoice),
            ("/ksef/send/json", """{"Faktura":{}}"""),
            ("/ksef/invoice", $$"""{"invoiceNumber":"FV/1","issueDate":"2026-03-24","saleDate":"2026-03-24","seller":{"nip":"1111111111","name":"Seller","address":{{address}}},"buyer":{"nip":"5265877635","name":"Buyer","address":{{address}}},"items":[{"name":"Item","unit":"szt.","quantity":1,"unitPrice":10,"vatRate":23}]}""")
        })
        {
            using var refused = await http.PostAsync(route, new StringContent(body, Encoding.UTF8,
                body.StartsWith('<') ? "application/xml" : "application/json"));
            await Waiting(refused);
        }
        Assert.DoesNotContain(host.Requests, request => request.Contains("/auth/"));

        ksef.Failure = null;
        var clock = Stopwatch.StartNew();
        HttpResponseMessage sent;
        do
        {
            await Task.Delay(100);
            sent = await Send(http);
        } while (sent.StatusCode == HttpStatusCode.ServiceUnavailable && clock.Elapsed < TimeSpan.FromSeconds(15));
        var result = await sent.Content.ReadAsStringAsync();
        Assert.True(sent.StatusCode == HttpStatusCode.OK, result);
        Assert.Contains("KSEF-1", result);
    }

    [Theory]
    [InlineData("key-a")]
    [InlineData("host-key")]
    public async Task RoutesWithoutAccessToken_WorkWithoutKeysAndLogin(string apiKey)
    {
        var ksef = new StubKsef { Failure = 503 };
        await using var host = await GatewayHost.Start(pool: typeof(TokenPool), withHostedServices: _ => { }, respond: ksef.Respond);
        using var http = host.Client(apiKey);
        http.DefaultRequestHeaders.Add("X-KSeF-NIP", "1111111111");
        const string storage = "https://api-test.ksef.mf.gov.pl/storage/";
        using var upo = await http.PostAsJsonAsync("/ksef/session-status/get-upo", new { uri = storage + "upo" });
        Assert.True(upo.StatusCode == HttpStatusCode.OK, await upo.Content.ReadAsStringAsync());
        using var parts = await http.PostAsJsonAsync("/ksef/batch-session/send-batch-parts", Batch(storage + "part"));
        Assert.True(parts.StatusCode == HttpStatusCode.OK, await parts.Content.ReadAsStringAsync());
        Assert.Equal(["GET /storage/upo", "PUT /storage/part"], host.Requests.Where(request => !request.EndsWith(Keys)));

        using var other = host.Client("key-a");
        other.DefaultRequestHeaders.Add("X-KSeF-NIP", "2222222222");
        using var denied = await other.PostAsJsonAsync("/ksef/session-status/get-upo", new { uri = storage + "upo" });
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
    }

    [Fact]
    public async Task HealthyKsef_KeysAreReadyAfterStart()
    {
        var ksef = new StubKsef();
        await using var host = await GatewayHost.Start(pool: typeof(TokenPool), withHostedServices: _ => { }, respond: ksef.Respond);
        using var http = host.Client("key-a");

        Assert.NotNull(host.Services.GetRequiredService<ICryptographyService>().KsefTokenPublicKeyId);
        using var sent = await Send(http);
        Assert.True(sent.StatusCode == HttpStatusCode.OK, await sent.Content.ReadAsStringAsync());
        Assert.Single(host.Requests, "GET " + Keys);
    }

    [Fact]
    public async Task SendWithoutLoginWaitsForKeysToo()
    {
        var ksef = new StubKsef { Failure = 503 };
        await using var host = await GatewayHost.Start(withHostedServices: _ => { }, respond: ksef.Respond);
        using var http = host.Client("key-a");
        using var refused = await Send(http);
        await Waiting(refused);
    }

    [Fact]
    public async Task Pauses_GrowToOneMinuteAndHonorRetryAfter_AndEveryFailureIsLogged()
    {
        var failures = 0;
        var crypto = new Mock<ICryptographyService>();
        crypto.Setup(x => x.WarmupAsync(It.IsAny<CancellationToken>())).Returns(() => ++failures switch
        {
            <= 8 => Task.FromException(new HttpRequestException("down")),
            9 => Task.FromException(new KSeF.Client.Core.Exceptions.KsefRateLimitException("slow down", 300)),
            _ => Task.CompletedTask
        });
        var time = new FastTime(100_000);
        var log = new Log();
        using var warmup = new KsefKeyWarmup(crypto.Object, log, time);
        await warmup.StartAsync(default);
        await warmup.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));

        // 30 s limits one attempt, 10 s is how long the start waits; the rest are pauses.
        Assert.Equal([1, 2, 4, 8, 16, 32, 60, 60, 300], time.Seconds.Where(s => s is not (10 or 30)));
        Assert.Equal(9, log.Warnings.Count);
        Assert.Contains(nameof(HttpRequestException), log.Warnings.First());
    }

    [Fact]
    public async Task Stop_EndsThePauseAtOnce()
    {
        var crypto = new Mock<ICryptographyService>();
        crypto.Setup(x => x.WarmupAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new KSeF.Client.Core.Exceptions.KsefRateLimitException("slow down", 3600));
        using var warmup = new KsefKeyWarmup(crypto.Object, new Log(), TimeProvider.System);
        await warmup.StartAsync(default);
        Assert.Equal(3600, warmup.RetryAfterSeconds);
        await warmup.StopAsync(default).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(warmup.ExecuteTask!.IsCompleted);
    }

    private static Task<HttpResponseMessage> Send(HttpClient http) =>
        http.PostAsync("/ksef/send", new StringContent(Invoice, Encoding.UTF8, "application/xml"));

    private static async Task Waiting(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.ServiceUnavailable, $"{(int)response.StatusCode}: {body}");
        Assert.True(response.Headers.RetryAfter?.Delta > TimeSpan.Zero, "Retry-After missing");
        Assert.Contains("waiting for the KSeF public keys", body);
    }

    /// <summary>Timers fire <paramref name="speed"/> times sooner; requested durations are recorded.</summary>
    private sealed class FastTime(int speed = 100) : TimeProvider
    {
        public ConcurrentQueue<int> Seconds { get; } = new();
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (dueTime == Timeout.InfiniteTimeSpan) return base.CreateTimer(callback, state, dueTime, period);
            Seconds.Enqueue((int)dueTime.TotalSeconds);
            // The limit of one attempt stays long enough for a local answer on a loaded machine.
            var real = dueTime.TotalSeconds == 30 ? TimeSpan.FromSeconds(2) : dueTime / speed;
            return base.CreateTimer(callback, state, real, period);
        }
    }

    private sealed class Log : ILogger<KsefKeyWarmup>
    {
        public ConcurrentQueue<string> Warnings { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        void ILogger.Log<TState>(LogLevel level, EventId id, TState state, Exception? error, Func<TState, Exception?, string> format)
        {
            if (level == LogLevel.Warning) Warnings.Enqueue(format(state, error));
        }
    }

    /// <summary>The KSeF answers needed to log in with a token and send one invoice.</summary>
    private sealed class StubKsef
    {
        /// <summary>Status of the public key answer; 0 never answers, null serves the keys.</summary>
        public volatile object? Failure;
        private static readonly string Certificate = CreateCertificate();

        public async Task Respond(HttpContext context)
        {
            var path = context.Request.Path.Value!;
            if (path == Keys && Failure is int status)
            {
                if (status == 0) await Task.Delay(Timeout.Infinite, context.RequestAborted);
                context.Response.StatusCode = status;
                if (status == 429) context.Response.Headers.RetryAfter = "2";
                return;
            }
            const string until = "9999-01-01T00:00:00Z";
            object token = new { token = "t", validUntil = until };
            await context.Response.WriteAsJsonAsync<object>(path switch
            {
                Keys => new[] { "KsefTokenEncryption", "SymmetricKeyEncryption" }.Select(usage => new
                {
                    certificate = Certificate, validFrom = "2020-01-01T00:00:00Z", validTo = until,
                    usage = new[] { usage }, publicKeyId = new string('A', 43) + "="
                }),
                "/v2/auth/challenge" => new { challenge = "20260101-CR-0000000000-0000000000-00", timestamp = "2026-01-01T00:00:00Z", timestampMs = 1 },
                "/v2/auth/ksef-token" => new { referenceNumber = "auth-1", authenticationToken = token },
                "/v2/auth/auth-1" => new { status = new { code = 200, description = "ok" } },
                "/v2/auth/token/redeem" => new { accessToken = token, refreshToken = token },
                "/v2/sessions/online" => new { referenceNumber = "session-1", validUntil = until },
                "/v2/sessions/online/session-1/invoices" => new { referenceNumber = "invoice-1" },
                "/v2/sessions/session-1/invoices/invoice-1" => new { ksefNumber = "KSEF-1", status = new { code = 200, description = "ok" } },
                _ => new { }
            });
        }

        private static string CreateCertificate()
        {
            using var key = RSA.Create(2048);
            using var certificate = new CertificateRequest("CN=ksef", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
                .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
            return Convert.ToBase64String(certificate.Export(X509ContentType.Cert));
        }
    }
}
