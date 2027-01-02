using System.Net;
using System.Net.Http.Json;
using KSeF.Client.Core.Interfaces.Clients;
using KSeF.Client.Core.Models.Authorization;
using KSeF.Client.DI;
using KSeFGateway.Api.Auth;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using static KSeFGateway.Api.Tests.Endpoints.OutboundScopeTests;

namespace KSeFGateway.Api.Tests.Endpoints;

/// <summary>KSeF failures of one company do not pause the others.</summary>
public class ContextIsolationTests
{
    private const string A = "1111111111";
    private const string B = "2222222222";

    [Fact]
    public async Task FailuresOfOneCompany_PauseOnlyThatCompany()
    {
        await using var host = await GatewayHost.Start();
        FailFor(host, A);
        using var a = host.Client("key-a");
        using var b = host.Client("key-b");
        for (var i = 0; i < 5; i++) Assert.Equal(HttpStatusCode.BadGateway, (await Close(a)).StatusCode);

        using var paused = await Close(a);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, paused.StatusCode);
        Assert.InRange(paused.Headers.RetryAfter!.Delta!.Value.TotalSeconds, 1, 30);
        Assert.Equal(HttpStatusCode.OK, (await Close(b)).StatusCode);
        Assert.Equal(6, host.Requests.Count);
    }

    [Fact]
    public async Task V2Reads_ShareThePauseOfTheirCompanyOnly()
    {
        await using var host = await GatewayHost.Start();
        FailFor(host, A);
        using var a = host.Client("key-a");
        using var b = host.Client("key-b");
        const string read = "/ksef/v2/sessions?sessionType=Online";
        for (var i = 0; i < 5; i++) Assert.Equal(HttpStatusCode.InternalServerError, (await a.GetAsync(read)).StatusCode);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await a.GetAsync(read)).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await Close(a)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await b.GetAsync(read)).StatusCode);
        Assert.Equal(6, host.Requests.Count);
    }

    [Fact]
    public async Task PausedCompany_WorksAgainAfterTheBreak()
    {
        await using var host = await GatewayHost.Start();
        host.Services.GetRequiredService<KSeFClientOptions>().CircuitBreaker.BreakDurationSeconds = 1;
        var failing = FailFor(host, A);
        using var a = host.Client("key-a");
        for (var i = 0; i < 5; i++) await Close(a);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await Close(a)).StatusCode);

        failing.Value = false;
        await Task.Delay(TimeSpan.FromSeconds(1.2));

        Assert.Equal(HttpStatusCode.OK, (await Close(a)).StatusCode);
    }

    [Fact]
    public async Task ParallelFailuresOfOneCompany_DoNotAffectAnother()
    {
        await using var host = await GatewayHost.Start();
        FailFor(host, A);
        using var a = host.Client("key-a");
        using var b = host.Client("key-b");

        var failed = Enumerable.Range(0, 10).Select(_ => Close(a)).ToArray();
        var passed = Enumerable.Range(0, 5).Select(_ => Close(b)).ToArray();
        await Task.WhenAll(failed);

        Assert.All(await Task.WhenAll(passed), r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await Close(a)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Close(b)).StatusCode);
    }

    [Fact]
    public async Task FailureCount_SurvivesHttpHandlerRotation()
    {
        await using var host = await GatewayHost.Start(handlerLifetime: TimeSpan.FromSeconds(1));
        FailFor(host, A);
        using var a = host.Client("key-a");
        for (var i = 0; i < 3; i++) await Close(a);
        var chains = host.Chains;
        await Task.Delay(TimeSpan.FromSeconds(1.5));

        for (var i = 0; i < 2; i++) await Close(a);

        Assert.True(host.Chains > chains);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await Close(a)).StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BackgroundLoginAndRefresh_CountForTheirCompany(bool refresh)
    {
        await using var host = await GatewayHost.Start(pool: typeof(SdkLoginPool));
        var pool = (SdkLoginPool)host.Services.GetRequiredService<TokenPool>();
        if (refresh)
        {
            await pool.GetAccessTokenAsync(A);
            await pool.GetAccessTokenAsync(B);
        }
        var broken = true;
        host.Respond = context => Reply(context, broken && pool.Calling == A);
        var before = host.Requests.Count;

        async Task Attempt(string nip)
        {
            pool.Calling = nip;
            pool.Only = nip;
            if (refresh) await pool.Refresh();
            else await pool.GetAccessTokenAsync(nip);
        }

        for (var i = 0; i < 6; i++) await Attempt(A);
        Assert.Equal(before + 5, host.Requests.Count);
        await Attempt(B);
        Assert.Equal(before + 6, host.Requests.Count);
    }

    private sealed class Switch { public bool Value = true; }

    private static Switch FailFor(GatewayHost host, string nip)
    {
        var failing = new Switch();
        host.Respond = context => Reply(context,
            failing.Value && context.Request.Headers.Authorization.ToString().StartsWith("Bearer access-" + nip, StringComparison.Ordinal));
        return failing;
    }

    private static Task Reply(HttpContext context, bool fail)
    {
        context.Response.StatusCode = fail ? 500 : 200;
        context.Response.ContentType = "application/json";
        return context.Response.WriteAsync("{}");
    }

    private static Task<HttpResponseMessage> Close(HttpClient http) => http.PostAsJsonAsync(
        "/ksef/online-session/close-online-session", new { sessionReferenceNumber = "20250625-SO-2C3E6C8000-B675CF5D68-07" });

    /// <summary>Logs in and refreshes through the real SDK transport.</summary>
    private sealed class SdkLoginPool(IServiceProvider services, ContextProvider provider) : FakePool(services, provider)
    {
        private readonly IServiceProvider root = services;
        public string Calling = "";
        public string? Only;

        protected override async Task<AuthenticationOperationStatusResponse> AuthenticateAsync(string nip, CancellationToken ct)
        {
            await CallKsef(ct);
            var result = await base.AuthenticateAsync(nip, ct);
            // Already due for refresh, with a usable refresh token.
            result.AccessToken.ValidUntil = DateTimeOffset.UtcNow;
            result.RefreshToken = new() { Token = "refresh-" + nip, ValidUntil = DateTimeOffset.MaxValue };
            return result;
        }

        protected override async Task<(string Token, DateTimeOffset ValidUntil)> RefreshAsync(string refreshToken, CancellationToken ct)
        {
            // The refresh loop visits every company; only the one under test reaches KSeF.
            if (refreshToken == "refresh-" + Only) await CallKsef(ct);
            return ("access-" + refreshToken, DateTimeOffset.UtcNow);
        }

        public Task Refresh() => RefreshActiveContextsAsync(CancellationToken.None);

        private async Task CallKsef(CancellationToken ct)
        {
            using var scope = root.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IKSeFClient>().GetAuthChallengeAsync(ct);
        }
    }
}
