using System.Collections.Concurrent;
using System.Net.Http.Headers;
using Microsoft.Extensions.DependencyInjection.Extensions;
using KSeF.Client.Core.Exceptions;
using KSeF.Client.DI;
using KSeF.Client.Http;
using KSeFGateway.Api.Auth;

namespace KSeFGateway.Api.Middleware;

/// <summary>Shared by every SDK client/DI scope in this process (one replica, one egress IP).</summary>
public sealed class KsefOperationLimiter(TimeProvider clock)
{
    private readonly ConcurrentDictionary<(string Context, string Operation), SlidingWindowCounter> _counters = new();

    public SlidingWindowCounter Counter(string nip, EndpointRateLimit limit, string method) =>
        _counters.GetOrAdd((limit.Key == "anonymous" ? "ip" : nip,
            limit.Key.StartsWith("other/") ? method + " " + limit.Key : limit.Key), _ => new(clock));
}

public static class OutboundScope
{
    /// <summary>KSeF serves batch, export and UPO files from the host of the called environment.</summary>
    public static void Require(Uri target, string baseUrl, string? hostHeader)
    {
        if (Uri.Compare(target, new Uri(baseUrl), UriComponents.SchemeAndServer,
                UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) != 0
            || hostHeader is not null && !hostHeader.Equals(target.Authority, StringComparison.OrdinalIgnoreCase))
            throw new BadHttpRequestException("Only HTTPS addresses on the KSeF API host are allowed.");
    }
}

/// <summary>One SDK circuit breaker per company, kept across HttpClient handler rotations.</summary>
public sealed class KsefCircuitBreakers(KSeFClientOptions options)
{
    internal static readonly HttpRequestOptionsKey<Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>> Next = new("ksef-next");
    private readonly ConcurrentDictionary<string, HttpMessageInvoker> _breakers = new();

    public HttpMessageInvoker For(string context) => _breakers.GetOrAdd(context, _ => new(
        new KsefCircuitBreakerHandler(new KsefCircuitBreakerOptions
        {
            FailureThreshold = options.CircuitBreaker.FailureThreshold,
            BreakDurationSeconds = options.CircuitBreaker.BreakDurationSeconds
        }) { InnerHandler = new RequestContinuation() }));

    // The rest of the chain belongs to the request, because the factory replaces it over time.
    private sealed class RequestContinuation : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            request.Options.TryGetValue(Next, out var next) ? next(request, cancellationToken)
                : throw new InvalidOperationException("Request has no continuation.");
    }
}

/// <summary>Counts every SDK HTTP attempt, including each page, status poll and retry.</summary>
public sealed class KsefRateLimitHandler(KsefOperationLimiter limiter, TokenPool pool, TimeProvider clock, KSeFClientOptions options, IHttpContextAccessor httpContextAccessor, KsefCircuitBreakers breakers) : DelegatingHandler
{
    private string? Company(HttpRequestMessage request) =>
        httpContextAccessor.HttpContext?.Items[TokenPool.RateLimitContextKey] as string
        ?? TokenPool.AuthenticatingNip.Value
        ?? pool.FindNipByAccessToken(request.Headers.Authorization?.Parameter);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Options.Set(KsefCircuitBreakers.Next, SendLimitedAsync);
        return breakers.For(Company(request) ?? "ip").SendAsync(request, cancellationToken);
    }

    private async Task<HttpResponseMessage> SendLimitedAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        OutboundScope.Require(request.RequestUri!, options.BaseUrl, request.Headers.Host);
        var path = request.RequestUri!.AbsolutePath;
        // The SDK's API version is part of its transport URL, not the resource category.
        if (path.StartsWith("/v2/", StringComparison.OrdinalIgnoreCase)) path = path[3..];
        var limit = KsefRateLimits.GetLimit(path);
        var nip = limit.Key == "anonymous" ? "ip"
            : Company(request)
                ?? throw new InvalidOperationException("Cannot identify KSeF context for rate limiting.");
        var counter = limiter.Counter(nip, limit, request.Method.Method);
        if (counter.TryConsume(limit) is { } denial)
            throw new KsefRateLimitException($"Rate limit for {limit.Key}", denial.RetryAfterSeconds, null, null!);

        // HttpClient repeats a request without content when a reused connection closes; a write goes out once.
        if (request.Method != HttpMethod.Get) request.Content ??= new ByteArrayContent([]);
        var response = await base.SendAsync(request, cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
        {
            // Parsed from a copy: reading Headers.RetryAfter would rewrite the value passed on to the caller.
            RetryConditionHeaderValue.TryParse(response.Headers.NonValidated.TryGetValues("Retry-After", out var raw)
                ? raw.ToString() : null, out var retry);
            if (retry?.Delta is { } delay) counter.DeferUntil(clock.GetUtcNow() + delay);
            else if (retry?.Date is { } deadline) counter.DeferUntil(deadline);
        }
        return response;
    }
}

public static class KsefRateLimitRegistration
{
    public static IHttpClientBuilder AddKsefOperationRateLimiting(this IHttpClientBuilder builder)
    {
        builder.Services.AddHttpContextAccessor();
        builder.Services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        builder.Services.TryAddSingleton<KsefOperationLimiter>();
        builder.Services.TryAddSingleton<KsefCircuitBreakers>();
        builder.Services.AddTransient<KsefRateLimitHandler>();
        // Redirect responses go back to the SDK as they are.
        builder.ConfigurePrimaryHttpMessageHandler((handler, _) =>
        {
            if (handler is SocketsHttpHandler transport) transport.AllowAutoRedirect = false;
        });
        return builder.AddHttpMessageHandler<KsefRateLimitHandler>();
    }
}
