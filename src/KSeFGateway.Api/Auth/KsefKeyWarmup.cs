using KSeF.Client.Core.Exceptions;
using KSeF.Client.Core.Interfaces.Services;

namespace KSeFGateway.Api.Auth;

/// <summary>A request needs the KSeF public keys and the gateway does not have them yet.</summary>
public sealed class KsefKeysUnavailableException()
    : Exception("The gateway is waiting for the KSeF public keys. Retry later.");

/// <summary>Fetches the KSeF public keys, retrying until KSeF serves them; the SDK refreshes them afterwards.</summary>
public sealed class KsefKeyWarmup(ICryptographyService crypto, ILogger<KsefKeyWarmup> logger, TimeProvider? timeProvider = null)
    : BackgroundService
{
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private readonly TaskCompletionSource _firstAttempt = new();

    /// <summary>Pause before the next attempt, for callers told to retry.</summary>
    public int RetryAfterSeconds { get; private set; } = 1;

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        await base.StartAsync(cancellationToken);
        // Lets the first request find the keys when KSeF answers promptly.
        await Task.WhenAny(_firstAttempt.Task, Task.Delay(TimeSpan.FromSeconds(10), _time, cancellationToken));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var backoff = TimeSpan.FromSeconds(1);
        while (true)
        {
            TimeSpan pause;
            try
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30), _time);
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, limit.Token);
                await crypto.WarmupAsync(attempt.Token);
                return;
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                pause = ex is KsefRateLimitException limited && limited.RecommendedDelay > backoff
                    ? limited.RecommendedDelay : backoff;
                RetryAfterSeconds = (int)Math.Ceiling(pause.TotalSeconds);
                logger.LogWarning(ex, "Fetching the KSeF public keys failed with {Error}; next attempt in {Seconds}s",
                    ex.GetType().Name, RetryAfterSeconds);
            }
            finally
            {
                _firstAttempt.TrySetResult();
            }
            await Task.Delay(pause, _time, stoppingToken);
            backoff = TimeSpan.FromSeconds(Math.Min(backoff.TotalSeconds * 2, 60));
        }
    }
}
