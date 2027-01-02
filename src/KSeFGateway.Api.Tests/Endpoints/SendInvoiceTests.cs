using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using KSeF.Client.Core.Exceptions;
using KSeF.Client.Core.Interfaces.Clients;
using KSeF.Client.Core.Interfaces.Services;
using KSeF.Client.Core.Models;
using KSeF.Client.Core.Models.Sessions;
using KSeF.Client.Core.Models.Sessions.OnlineSession;
using KSeFGateway.Api.Endpoints;
using KSeFGateway.Api.Middleware;
using KSeFGateway.Api.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace KSeFGateway.Api.Tests.Endpoints;

public class SendInvoiceTests
{
    private readonly Mock<IKSeFClient> client = new();
    private readonly Mock<ICryptographyService> crypto = new();
    private readonly Clock clock = new();
    private readonly CancellationTokenSource cancellation = new();
    private int polls;
    private int closes;
    private OpenOnlineSessionRequest? opened;
    private readonly List<CancellationToken> tokens = [];
    private Exception? closeError;

    public SendInvoiceTests()
    {
        crypto.Setup(x => x.GetEncryptionData()).Returns(new EncryptionData
        {
            CipherKey = new byte[32], CipherIv = new byte[16],
            EncryptionInfo = new() { EncryptedSymmetricKey = "key", InitializationVector = "iv", PublicKeyId = new string('A', 43) + "=" }
        });
        crypto.Setup(x => x.EncryptBytesWithAES256(It.IsAny<byte[]>(), It.IsAny<byte[]>(), It.IsAny<byte[]>())).Returns(new byte[16]);
        crypto.Setup(x => x.GetMetaData(It.IsAny<byte[]>())).Returns(new FileMetadata { HashSHA = "hash", FileSize = 16 });
        client.Setup(x => x.OpenOnlineSessionAsync(It.IsAny<OpenOnlineSessionRequest>(), "token", It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<OpenOnlineSessionRequest, string, string, CancellationToken>((r, _, _, ct) => { ct.ThrowIfCancellationRequested(); opened = r; tokens.Add(ct); })
            .ReturnsAsync(new OpenOnlineSessionResponse { ReferenceNumber = "session" });
        client.Setup(x => x.SendOnlineSessionInvoiceAsync(It.IsAny<SendInvoiceRequest>(), "session", "token", It.IsAny<CancellationToken>()))
            .Callback<SendInvoiceRequest, string, string, CancellationToken>((_, _, _, ct) => { ct.ThrowIfCancellationRequested(); tokens.Add(ct); })
            .ReturnsAsync(new SendInvoiceResponse { ReferenceNumber = "invoice" });
        client.Setup(x => x.CloseOnlineSessionAsync("session", "token", It.IsAny<CancellationToken>()))
            .Returns<string, string, CancellationToken>((_, _, ct) => { closes++; tokens.Add(ct); ct.ThrowIfCancellationRequested(); return closeError is null ? Task.CompletedTask : Task.FromException(closeError); });
        Status(() => Invoice(200, "accepted", "KSEF-123"));
    }

    private static SessionInvoice Invoice(int code, string? description = null, string? number = null) =>
        new() { Status = new InvoiceStatusInfo { Code = code, Description = description! }, KsefNumber = number! };

    private void Status(Func<SessionInvoice> status) =>
        client.Setup(x => x.GetSessionInvoiceAsync("session", "invoice", "token", It.IsAny<CancellationToken>()))
            .Returns<string, string, string, CancellationToken>((_, _, _, ct) => { ct.ThrowIfCancellationRequested(); polls++; tokens.Add(ct); return Task.FromResult(status()); });

    private async Task<IResult> Send()
    {
        var method = typeof(WorkflowEndpoints).GetMethod("SendInvoiceXml", BindingFlags.Static | BindingFlags.NonPublic)!;
        try
        {
            return await (Task<IResult>)method.Invoke(null, ["<Faktura/>", "token", () => { }, client.Object, crypto.Object,
                NullLogger.Instance, cancellation.Token, clock, (Func<TimeSpan, CancellationToken, Task>)((duration, ct) =>
                { ct.ThrowIfCancellationRequested(); clock.Advance(duration); return Task.CompletedTask; })])!;
        }
        catch (TargetInvocationException ex) { ExceptionDispatchInfo.Capture(ex.InnerException!).Throw(); throw; }
    }

    private static ApiResponse Body(IResult result) => Assert.IsType<ApiResponse>(Assert.IsAssignableFrom<IValueHttpResult>(result).Value);

    [Theory]
    [InlineData(100)]
    [InlineData(150)]
    public async Task Send_ProcessingDescription_ContinuesPolling(int code)
    {
        Status(() => polls == 1 ? Invoice(code, "processing") : Invoice(200, "accepted", "KSEF-123"));
        var body = Body(await Send());
        Assert.True(body.Success);
        Assert.Equal(2, polls);
        Assert.Equal("KSEF-123", JsonSerializer.SerializeToElement(body.Data).GetProperty("ksefNumber").GetString());
        Assert.Equal(1, closes);
    }

    private static Exception Failure(string kind) => kind switch
    {
        "network" => new HttpRequestException("connection reset"),
        // The SDK wraps errors from reading a response body in InvalidOperationException.
        "truncated" => new InvalidOperationException("read failed", new HttpIOException(HttpRequestError.ResponseEnded)),
        "unreadable" => new InvalidOperationException("read failed", new JsonException("bad json")),
        "json-null" => new InvalidOperationException("read failed", new InvalidOperationException("null value")),
        "timeout" => new TaskCanceledException("request timed out", new TimeoutException()),
        "429" => new KsefRateLimitException("limited", 7, null, null!),
        "circuit" => new KsefCircuitBreakerOpenException("open", TimeSpan.FromSeconds(17)),
        _ => new KsefApiException("upstream", (System.Net.HttpStatusCode)int.Parse(kind), null!, null!)
    };

    private void SendFails(Exception error) =>
        client.Setup(x => x.SendOnlineSessionInvoiceAsync(It.IsAny<SendInvoiceRequest>(), "session", "token", It.IsAny<CancellationToken>()))
            .ThrowsAsync(error);

    private void SentOnce() => client.Verify(x => x.SendOnlineSessionInvoiceAsync(
        It.IsAny<SendInvoiceRequest>(), "session", "token", It.IsAny<CancellationToken>()), Times.Once);

    private static JsonElement Unresolved(IResult result, string status, string? invoice = "invoice")
    {
        Assert.Equal(502, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.False(Body(result).Success);
        Assert.NotEmpty(Body(result).Error!);
        var data = JsonSerializer.SerializeToElement(Body(result).Data);
        Assert.Equal(status, data.GetProperty("status").GetString());
        Assert.Equal("session", data.GetProperty("sessionReferenceNumber").GetString());
        Assert.Equal(invoice, data.GetProperty("invoiceReferenceNumber").GetString());
        return data;
    }

    [Theory]
    [InlineData("network")] [InlineData("timeout")] [InlineData("429")] [InlineData("circuit")]
    [InlineData("500")] [InlineData("503")] [InlineData("truncated")] [InlineData("unreadable")]
    [InlineData("json-null")]
    public async Task Send_TransientStatusFailure_KeepsPolling(string kind)
    {
        Status(() => polls == 1 ? throw Failure(kind) : Invoice(200, "accepted", "KSEF-123"));
        Assert.True(Body(await Send()).Success);
        Assert.Equal(2, polls);
        Assert.Equal(1, closes);
        SentOnce();
    }

    [Theory]
    [InlineData("network")] [InlineData("circuit")] [InlineData("503")]
    public async Task Send_LastingTransientStatusFailure_ReturnsUnknownAfterTimeout(string kind)
    {
        Status(() => throw Failure(kind));
        Unresolved(await Send(), "unknown");
        Assert.Equal(TimeSpan.FromSeconds(60), clock.Elapsed);
        SentOnce();
    }

    [Theory]
    [InlineData(7, 9)]
    [InlineData(1, 4)]
    public async Task Send_StatusRateLimit_WaitsAtLeastRetryAfter(int retryAfter, int elapsed)
    {
        Status(() => polls == 1 ? throw new KsefRateLimitException("limited", retryAfter, null, null!) : Invoice(200, "accepted", "KSEF-123"));
        Assert.True(Body(await Send()).Success);
        Assert.Equal(TimeSpan.FromSeconds(elapsed), clock.Elapsed);
        SentOnce();
    }

    [Fact]
    public async Task Send_StatusRateLimitBeyondDeadline_DoesNotPollAgain()
    {
        Status(() => throw new KsefRateLimitException("limited", 120, null, null!));
        Unresolved(await Send(), "unknown");
        Assert.Equal(1, polls);
        Assert.Equal(TimeSpan.FromSeconds(2), clock.Elapsed);
    }

    [Theory]
    [InlineData("400")] [InlineData("401")] [InlineData("404")]
    public async Task Send_LastingStatusRefusal_ReturnsUnknownAtOnce(string kind)
    {
        Status(() => throw Failure(kind));
        closeError = new InvalidOperationException("close failed");
        Unresolved(await Send(), "unknown");
        Assert.Equal(1, polls);
        Assert.Equal(1, closes);
        SentOnce();
    }

    [Theory]
    [InlineData("network")] [InlineData("timeout")] [InlineData("408")] [InlineData("500")] [InlineData("503")]
    [InlineData("truncated")] [InlineData("unreadable")]
    [InlineData("json-null")]
    public async Task Send_UnconfirmedSubmission_ReturnsUnknownWithSessionNumber(string kind)
    {
        SendFails(Failure(kind));
        Unresolved(await Send(), "unknown", invoice: null);
        Assert.Equal(0, polls);
        Assert.Equal(1, closes);
        SentOnce();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public async Task Send_NoInvoiceReference_ReturnsUnknownWithSessionNumber(string? reference)
    {
        client.Setup(x => x.SendOnlineSessionInvoiceAsync(It.IsAny<SendInvoiceRequest>(), "session", "token", It.IsAny<CancellationToken>()))
            .ReturnsAsync(reference is null ? null! : new SendInvoiceResponse { ReferenceNumber = reference });
        Unresolved(await Send(), "unknown", invoice: null);
        client.Verify(x => x.GetSessionInvoiceAsync("session", It.IsAny<string>(), "token", It.IsAny<CancellationToken>()), Times.Never);
        Assert.Equal(1, closes);
        SentOnce();
    }

    [Fact]
    public async Task Send_EmptyStatusThenAccepted_ReturnsAccepted()
    {
        Status(() => polls == 1 ? null! : Invoice(200, "accepted", "KSEF-123"));
        var data = JsonSerializer.SerializeToElement(Body(await Send()).Data);
        Assert.Equal("accepted", data.GetProperty("status").GetString());
        Assert.Equal("KSEF-123", data.GetProperty("ksefNumber").GetString());
        Assert.Equal(2, polls);
        SentOnce();
    }

    [Theory]
    [InlineData("400")] [InlineData("409")] [InlineData("429")] [InlineData("circuit")]
    public async Task Send_RefusedSubmission_PropagatesError(string kind)
    {
        var error = Failure(kind);
        SendFails(error);
        Assert.Same(error, await Assert.ThrowsAnyAsync<Exception>(Send));
        Assert.Equal(1, closes);
        SentOnce();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Send_Duplicate_ReturnsOriginalNumbersWhenProvided(bool provided)
    {
        var status = Invoice(440, "duplicate");
        if (provided)
            status.Status.Extensions = new Dictionary<string, string> { ["originalKsefNumber"] = "KSEF-1", ["originalSessionReferenceNumber"] = "session-1" };
        Status(() => status);
        var data = Unresolved(await Send(), "rejected");
        Assert.Equal(440, data.GetProperty("code").GetInt32());
        Assert.Equal(provided, data.TryGetProperty("originalKsefNumber", out var number));
        Assert.Equal(provided, data.TryGetProperty("originalSessionReferenceNumber", out var session));
        if (provided) Assert.Equal(("KSEF-1", "session-1"), (number.GetString(), session.GetString()));
        SentOnce();
    }

    [Fact]
    public async Task Send_CallerDisconnects_ClosesSessionWithActiveBoundedToken()
    {
        Status(() => { cancellation.Cancel(); throw new OperationCanceledException(cancellation.Token); });
        bool? active = null, bounded = null;
        client.Setup(x => x.CloseOnlineSessionAsync("session", "token", It.IsAny<CancellationToken>()))
            .Returns<string, string, CancellationToken>((_, _, ct) =>
            {
                (active, bounded) = (!ct.IsCancellationRequested, ct.CanBeCanceled);
                ct.ThrowIfCancellationRequested();
                return Task.CompletedTask;
            });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(Send);
        Assert.True(active);
        Assert.True(bounded);
        SentOnce();
    }

    [Fact]
    public async Task Send_NoDefiniteResponse_ReturnsUnknownAndClosesSession()
    {
        SendFails(new InvalidOperationException("send failed"));
        Unresolved(await Send(), "unknown", invoice: null);
        SentOnce();
        Assert.Equal(1, closes);
    }

    [Fact]
    public async Task Send_Cancellation_PropagatesAndClosesSession()
    {
        Status(() => { cancellation.Cancel(); throw new OperationCanceledException(cancellation.Token); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(Send);
        Assert.Equal(1, polls);
        Assert.Equal(1, closes);
    }

    [Fact]
    public async Task Send_OpenFails_DoesNotCloseSession()
    {
        client.Setup(x => x.OpenOnlineSessionAsync(It.IsAny<OpenOnlineSessionRequest>(), "token", It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("open failed"));
        Assert.Equal("open failed", (await Assert.ThrowsAsync<InvalidOperationException>(Send)).Message);
        Assert.Equal(0, closes);
    }

    [Theory]
    [InlineData(405)] [InlineData(410)] [InlineData(415)] [InlineData(430)] [InlineData(435)]
    [InlineData(440)] [InlineData(450)] [InlineData(500)] [InlineData(550)]
    public async Task Send_Rejected_ContainsCodeAndDescription(int code)
    {
        Status(() => Invoice(code, "rejected"));
        var result = await Send();
        Assert.Equal(502, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.False(Body(result).Success);
        Assert.Contains(code.ToString(), Body(result).Error);
        Assert.Contains("rejected", Body(result).Error);
        Assert.Equal(code, Unresolved(result, "rejected").GetProperty("code").GetInt32());
        SentOnce();
        Assert.Equal(1, polls);
        Assert.Equal(1, closes);
    }

    [Fact]
    public async Task Send_UnlistedStatusCode_ContinuesPolling()
    {
        Status(() => polls == 1 ? Invoice(999, "new code") : Invoice(200, "accepted", "KSEF-123"));
        var data = JsonSerializer.SerializeToElement(Body(await Send()).Data);
        Assert.Equal("accepted", data.GetProperty("status").GetString());
        Assert.Equal("KSEF-123", data.GetProperty("ksefNumber").GetString());
        Assert.Equal(2, polls);
        Assert.Equal(1, closes);
        SentOnce();
    }

    [Fact]
    public async Task Send_LastingUnlistedStatusCode_ReturnsUnknownAfterTimeout()
    {
        Status(() => Invoice(999, "new code"));
        Unresolved(await Send(), "unknown");
        Assert.Equal(TimeSpan.FromSeconds(60), clock.Elapsed);
        Assert.Equal(1, closes);
        SentOnce();
    }

    [Theory]
    [InlineData(100)] [InlineData(150)] [InlineData(200)]
    public async Task Send_Timeout_IsBoundedAndDistinctFromRejection(int code)
    {
        Status(() => Invoice(code, "processing"));
        var result = await Send();
        Assert.Equal(502, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Contains("timeout", Body(result).Error, StringComparison.OrdinalIgnoreCase);
        Assert.InRange(clock.Elapsed.TotalSeconds, 60, 60);
        Assert.InRange(polls, 1, 30);
        Assert.Equal(1, closes);
        Unresolved(result, "unknown");
        SentOnce();
    }

    [Fact]
    public async Task Send_PassesCancellationAndPublicKeyIdToSdk()
    {
        Assert.True(Body(await Send()).Success);
        Assert.Equal(4, tokens.Count);
        Assert.Equal(cancellation.Token, tokens[0]);
        Assert.Equal(cancellation.Token, tokens[1]);
        Assert.True(tokens[2].CanBeCanceled);
        Assert.NotEqual(cancellation.Token, tokens[3]);
        Assert.True(tokens[3].CanBeCanceled);
        Assert.Equal(new string('A', 43) + "=", opened!.Encryption.PublicKeyId);
    }

    [Fact]
    public async Task Send_SlowStatus_TimeCountsTowardTotalTimeout()
    {
        Status(() => { clock.Advance(TimeSpan.FromSeconds(19)); return Invoice(150); });
        var result = await Send();
        Assert.Contains("timeout", Body(result).Error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(3, polls);
        Assert.Equal(1, closes);
    }

    [Fact]
    public async Task Send_CloseFails_DoesNotMaskAcceptedInvoice()
    {
        closeError = new InvalidOperationException("close failed");
        Assert.True(Body(await Send()).Success);
        Assert.Equal(1, closes);
    }

    [Fact]
    public async Task Send_NullStatus_WaitsUntilTimeout()
    {
        Status(() => null!);
        Assert.Contains("timeout", Body(await Send()).Error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(TimeSpan.FromSeconds(60), clock.Elapsed);
    }

    private sealed class Clock : TimeProvider
    {
        public TimeSpan Elapsed { get; private set; }
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Elapsed.Ticks;
        public void Advance(TimeSpan duration) => Elapsed += duration;
    }
}
