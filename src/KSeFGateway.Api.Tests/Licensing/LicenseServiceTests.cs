using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using KSeFGateway.Api.Auth;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using KSeFGateway.Api.Licensing;

namespace KSeFGateway.Api.Tests.Licensing;

public class LicenseServiceTests
{
    private const string JwksUrl = "https://sellf.example.com/api/licenses/jwks?seller=test";
    private const string RevocationUrl = "https://sellf.example.com/api/licenses/revoked?seller=test";
    private const string Kid = "test-kid";

    private static (string PublicKeyPem, ECDsa PrivateKey) GenerateKeyPair()
    {
        var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return (ecdsa.ExportSubjectPublicKeyInfoPem(), ecdsa);
    }

    private static string SignToken(ECDsa privateKey, object claims)
    {
        var payloadJson = JsonSerializer.Serialize(claims);
        var payloadB64 = Base64UrlEncode(Encoding.UTF8.GetBytes(payloadJson));
        var sig = privateKey.SignData(Encoding.UTF8.GetBytes(payloadB64), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        return $"{payloadB64}.{Base64UrlEncode(sig)}";
    }

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    private static object ValidClaims(long? exp = null, string product = LicenseService.ProductSlug, string order = "order-1") => new
    {
        v = 1,
        kid = Kid,
        product,
        email = "buyer@example.com",
        order,
        tier = "unlimited",
        iat = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
        exp,
    };

    private static LicenseService MakeService(
        string? licenseToken,
        Func<HttpRequestMessage, HttpResponseMessage>? jwksResponder = null,
        Func<HttpRequestMessage, HttpResponseMessage>? revocationResponder = null,
        TimeProvider? clock = null,
        Dictionary<string, string?>? settings = null,
        TimeSpan? freshTtl = null)
    {
        var jwksHandler = new FakeHttpMessageHandler(jwksResponder ?? (_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
        var revocationHandler = new FakeHttpMessageHandler(revocationResponder ?? (_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"order_hashes":[]}"""),
        }));

        var jwksClient = new JwksClient(new HttpClient(jwksHandler), JwksUrl, NullLogger<JwksClient>.Instance, freshTtl);
        var revocationClient = new RevocationClient(new HttpClient(revocationHandler), RevocationUrl, NullLogger<RevocationClient>.Instance);

        return new LicenseService(jwksClient, revocationClient, Config(licenseToken, settings),
            NullLogger<LicenseService>.Instance, clock);
    }

    private static IConfiguration Config(string? licenseToken, Dictionary<string, string?>? settings = null)
    {
        var values = settings ?? [];
        values["GATEWAY_LICENSE"] = licenseToken;
        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private static HttpResponseMessage JwksOk(string publicKeyPem) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(new
        {
            keys = new[] { new { kid = Kid, alg = "ES256", pem = publicKeyPem } },
        })),
    };

    [Fact]
    public async Task RefreshAsync_NoLicenseConfigured_IsFreeTier()
    {
        var service = MakeService(licenseToken: null);

        await service.RefreshAsync();

        Assert.False(service.IsLicensed);
        Assert.Equal(LicenseService.FreeMaxNips, service.MaxNips);
    }

    [Fact]
    public async Task RefreshAsync_ValidLicense_IsUnlimited()
    {
        var (publicKeyPem, privateKey) = GenerateKeyPair();
        var token = SignToken(privateKey, ValidClaims());
        var service = MakeService(token, jwksResponder: _ => JwksOk(publicKeyPem));

        await service.RefreshAsync();

        Assert.True(service.IsLicensed);
        Assert.Equal(int.MaxValue, service.MaxNips);
        Assert.Equal("order-1", service.Claims!.Order);
    }

    [Fact]
    public async Task RefreshAsync_MalformedToken_IsFreeTier()
    {
        var service = MakeService("not-a-valid-token-at-all");

        await service.RefreshAsync();

        Assert.False(service.IsLicensed);
        Assert.Equal(LicenseService.FreeMaxNips, service.MaxNips);
    }

    [Fact]
    public async Task RefreshAsync_WrongProduct_IsFreeTier()
    {
        var (publicKeyPem, privateKey) = GenerateKeyPair();
        var token = SignToken(privateKey, ValidClaims(product: "some-other-product"));
        var service = MakeService(token, jwksResponder: _ => JwksOk(publicKeyPem));

        await service.RefreshAsync();

        Assert.False(service.IsLicensed);
    }

    [Fact]
    public async Task RefreshAsync_ExpiredLicense_IsFreeTier()
    {
        var (publicKeyPem, privateKey) = GenerateKeyPair();
        var token = SignToken(privateKey, ValidClaims(exp: DateTimeOffset.UtcNow.AddDays(-1).ToUnixTimeSeconds()));
        var service = MakeService(token, jwksResponder: _ => JwksOk(publicKeyPem));

        await service.RefreshAsync();

        Assert.False(service.IsLicensed);
    }

    [Fact]
    public async Task RefreshAsync_RevokedLicense_IsFreeTierEvenThoughSignatureValid()
    {
        var (publicKeyPem, privateKey) = GenerateKeyPair();
        var token = SignToken(privateKey, ValidClaims(order: "revoked-order"));
        var revokedHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("revoked-order"))).ToLowerInvariant();
        var service = MakeService(
            token,
            jwksResponder: _ => JwksOk(publicKeyPem),
            revocationResponder: _ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($$"""{"order_hashes":["{{revokedHash}}"]}"""),
            });

        await service.RefreshAsync();

        Assert.False(service.IsLicensed);
    }

    [Fact]
    public async Task RefreshAsync_JwksUnreachable_FailsClosedToFreeTier()
    {
        var (publicKeyPem, privateKey) = GenerateKeyPair();
        var token = SignToken(privateKey, ValidClaims());
        // jwksResponder defaults to 503 (unreachable) via MakeService's default
        var service = MakeService(token);

        await service.RefreshAsync();

        Assert.False(service.IsLicensed);
        Assert.Equal(LicenseService.FreeMaxNips, service.MaxNips);
    }

    [Fact]
    public async Task RefreshAsync_KidNotInJwks_IsFreeTier()
    {
        var (publicKeyPem, privateKey) = GenerateKeyPair();
        var token = SignToken(privateKey, ValidClaims());
        var service = MakeService(token, jwksResponder: _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"keys":[{"kid":"different-kid","alg":"ES256","pem":"whatever"}]}"""),
        });

        await service.RefreshAsync();

        Assert.False(service.IsLicensed);
    }

    [Fact]
    public async Task UnreachableKeys_AreRetriedEveryMinuteUntilVerified_ThenEverySixHours()
    {
        var (publicKeyPem, privateKey) = GenerateKeyPair();
        var clock = new Clock();
        var fetches = 0;
        var file = Path.GetTempFileName();
        await File.WriteAllTextAsync(file, """[{"nip":"1111111111","token":"a"},{"nip":"2222222222","token":"b"}]""");
        var settings = new Dictionary<string, string?> { ["KSEF_CONTEXTS_FILE"] = file };
        var service = MakeService(SignToken(privateKey, ValidClaims()),
            jwksResponder: _ => ++fetches < 3 ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : JwksOk(publicKeyPem),
            clock: clock, settings: settings);
        var contexts = new ContextProvider(Config(null, settings), NullLogger<ContextProvider>.Instance, service);
        await service.StartAsync(default);
        try
        {
            for (var attempt = 1; attempt < 3; attempt++)
            {
                Assert.Equal(TimeSpan.FromMinutes(1), await clock.NextDelay());
                Assert.False(service.IsLicensed);
                Assert.Null(contexts.GetByNip("2222222222"));
                clock.Fire();
            }
            Assert.Equal(TimeSpan.FromHours(6), await clock.NextDelay());
            Assert.True(service.IsLicensed);
            Assert.NotNull(contexts.GetByNip("2222222222"));
        }
        finally { await service.StopAsync(default); File.Delete(file); }
    }

    [Fact]
    public async Task StartAfterRefresh_WaitsBeforeFetchingKeysAgain()
    {
        var (_, privateKey) = GenerateKeyPair();
        var clock = new Clock();
        var fetches = 0;
        var service = MakeService(SignToken(privateKey, ValidClaims()),
            jwksResponder: _ => { fetches++; return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable); },
            clock: clock);
        await service.RefreshAsync();
        await service.StartAsync(default);
        try
        {
            Assert.Equal(TimeSpan.FromMinutes(1), await clock.NextDelay());
            Assert.Equal(1, fetches);
            clock.Fire();
            await clock.NextDelay();
            Assert.Equal(2, fetches);
        }
        finally { await service.StopAsync(default); }
    }

    [Fact]
    public async Task FailedDownloadServedFromCopy_StaysLicensedAndIsRetriedAfterAMinute()
    {
        var (publicKeyPem, privateKey) = GenerateKeyPair();
        var clock = new Clock();
        var fetches = 0;
        var service = MakeService(SignToken(privateKey, ValidClaims()),
            jwksResponder: _ => ++fetches == 2 ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : JwksOk(publicKeyPem),
            clock: clock, freshTtl: TimeSpan.Zero);
        await service.StartAsync(default);
        try
        {
            foreach (var delay in new[] { TimeSpan.FromHours(6), TimeSpan.FromMinutes(1), TimeSpan.FromHours(6) })
            {
                Assert.Equal(delay, await clock.NextDelay());
                Assert.True(service.IsLicensed);
                clock.Fire();
            }
        }
        finally { await service.StopAsync(default); }
    }

    [Theory]
    [InlineData("revoked")]
    [InlineData("expired")]
    [InlineData("invalid")]
    [InlineData("malformed")]
    [InlineData("none")]
    public async Task RejectedOrMissingLicense_IsCheckedEverySixHours(string kind)
    {
        var (publicKeyPem, privateKey) = GenerateKeyPair();
        var clock = new Clock();
        var revokedHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("order-1"))).ToLowerInvariant();
        var token = kind switch
        {
            "none" => null,
            "malformed" => "not-a-token",
            "expired" => SignToken(privateKey, ValidClaims(exp: 1)),
            "invalid" => SignToken(privateKey, ValidClaims(product: "other")),
            _ => SignToken(privateKey, ValidClaims())
        };
        var service = MakeService(token, jwksResponder: _ => JwksOk(publicKeyPem),
            revocationResponder: _ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($$"""{"order_hashes":["{{(kind == "revoked" ? revokedHash : "")}}"]}"""),
            }, clock: clock);
        await service.StartAsync(default);
        try
        {
            Assert.Equal(TimeSpan.FromHours(6), await clock.NextDelay());
            Assert.False(service.IsLicensed);
        }
        finally { await service.StopAsync(default); }
    }

    /// <summary>Records each requested delay; <see cref="Fire"/> ends the latest one without waiting.</summary>
    private sealed class Clock : TimeProvider
    {
        private readonly Channel<TimeSpan> _delays = Channel.CreateUnbounded<TimeSpan>();
        private Action _fire = () => { };
        public Task<TimeSpan> NextDelay() => _delays.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        public void Fire() => _fire();
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            _fire = () => callback(state);
            _delays.Writer.TryWrite(dueTime);
            return new Timer();
        }
        private sealed class Timer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;
            public void Dispose() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
