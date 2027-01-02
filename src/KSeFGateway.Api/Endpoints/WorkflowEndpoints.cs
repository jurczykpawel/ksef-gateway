using System.Text;
using System.Text.Json;
using KSeF.Client.Api.Builders.Online;
using KSeF.Client.Core.Exceptions;
using KSeF.Client.Core.Interfaces.Clients;
using KSeF.Client.Core.Interfaces.Services;
using KSeF.Client.Core.Models.Sessions;
using KSeF.Client.Core.Models.Sessions.OnlineSession;
using KSeFGateway.Api.Auth;
using KSeFGateway.Api.Discovery;
using KSeFGateway.Api.Invoice;
using KSeFGateway.Api.Middleware;
using KSeFGateway.Api.Models;
using Microsoft.AspNetCore.Mvc;

namespace KSeFGateway.Api.Endpoints;

public static class WorkflowEndpoints
{
    // Let the validator report missing reference fields individually; keep required numeric
    // properties enforced by the JSON reader (zero is a valid price/VAT value).
    private static readonly JsonSerializerOptions InvoiceJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new ExactDecimalConverter(), new XmlTextConverter() },
        TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver
        {
            Modifiers = { type => {
                foreach (var property in type.Properties)
                    if (!property.PropertyType.IsValueType) property.IsRequired = false;
            } }
        }
    };

    public static void MapWorkflowEndpoints(this WebApplication app)
    {
        // POST /ksef/send - accepts raw XML invoice
        app.MapPost("/ksef/send", async (HttpContext httpContext) =>
        {
            var pool = httpContext.RequestServices.GetRequiredService<TokenPool>();
            var ctxProvider = httpContext.RequestServices.GetRequiredService<ContextProvider>();
            var ksefClient = httpContext.RequestServices.GetRequiredService<IKSeFClient>();
            var cryptoService = httpContext.RequestServices.GetRequiredService<ICryptographyService>();
            var logger = httpContext.RequestServices.GetRequiredService<ILogger<Program>>();

            string invoiceXml;
            using (var reader = new StreamReader(httpContext.Request.Body, Encoding.UTF8))
                invoiceXml = await reader.ReadToEndAsync(httpContext.RequestAborted);

            if (string.IsNullOrWhiteSpace(invoiceXml))
                return Results.Json(ApiResponse.Fail("Empty request body. Send FA(3) XML."), statusCode: 400);

            if (!invoiceXml.TrimStart().StartsWith("<?xml") && !invoiceXml.TrimStart().StartsWith("<Faktura"))
                return Results.Json(ApiResponse.Fail("Body must be FA(3) XML."), statusCode: 400);

            var nip = ContextResolver.ResolveNip(httpContext, ctxProvider, invoiceXml);
            if (nip is null)
                return Results.Json(ApiResponse.Fail("Cannot determine NIP. Set X-KSeF-NIP header or include seller NIP in invoice."), statusCode: 400);

            var accessToken = await pool.GetAccessTokenAsync(nip, httpContext.RequestAborted);
            if (accessToken is null)
                return Results.Json(ApiResponse.Fail($"Not authenticated with KSeF for NIP {nip}"), statusCode: 503);

            return await pool.ClearOnRejectionAsync(nip, accessToken,
                () => SendInvoiceXml(invoiceXml, accessToken, () => pool.DropToken(nip, accessToken), ksefClient, cryptoService, logger, httpContext.RequestAborted));
        })
        .WithTags("Workflows")
        .WithName("send_invoice")
        .Accepts<string>("application/xml");

        // GET /ksef/invoice/{ksefNumber} - download invoice XML
        app.MapGet("/ksef/invoice/{ksefNumber}", async (
            string ksefNumber,
            [FromServices] IKSeFClient ksefClient,
            [FromServices] TokenPool pool,
            [FromServices] ContextProvider ctxProvider,
            HttpContext httpContext) =>
        {
            var nip = ResolveReaderNip(httpContext, ctxProvider, ksefNumber);
            var accessToken = await pool.GetAccessTokenAsync(nip, httpContext.RequestAborted);
            if (accessToken is null)
                return Results.Json(ApiResponse.Fail("Not authenticated"), statusCode: 503);

            var xml = await pool.ReadAsync(nip, accessToken,
                token => ksefClient.GetInvoiceAsync(ksefNumber, token, httpContext.RequestAborted), httpContext.RequestAborted);
            return Results.Content(xml, "application/xml");
        })
        .WithTags("Workflows")
        .WithName("get_invoice");

        // GET /ksef/invoice/{ksefNumber}/pdf
        app.MapGet("/ksef/invoice/{ksefNumber}/pdf", async (
            string ksefNumber,
            [FromServices] IKSeFClient ksefClient,
            [FromServices] TokenPool pool,
            [FromServices] ContextProvider ctxProvider,
            [FromServices] IConfiguration config,
            [FromServices] IHttpClientFactory httpClientFactory,
            HttpContext httpContext) =>
        {
            var nip = ResolveReaderNip(httpContext, ctxProvider, ksefNumber);
            var accessToken = await pool.GetAccessTokenAsync(nip, httpContext.RequestAborted);
            if (accessToken is null)
                return Results.Json(ApiResponse.Fail("Not authenticated"), statusCode: 503);

            return await EndpointErrorHandling.Guard(async () =>
            {
                var xml = await pool.ReadAsync(nip, accessToken,
                    token => ksefClient.GetInvoiceAsync(ksefNumber, token, httpContext.RequestAborted), httpContext.RequestAborted);
                var pdfResponse = await PdfService.RequestAsync(httpClientFactory, config,
                    $"/pdf/invoice?nrKSeF={Uri.EscapeDataString(ksefNumber)}", xml, "application/xml", httpContext.RequestAborted);
                if ((int)pdfResponse.Status is < 200 or >= 300)
                    return Results.Json(ApiResponse.Fail("PDF generation failed"), statusCode: 502);

                var pdfBytes = pdfResponse.Body;
                return Results.File(pdfBytes, "application/pdf", $"faktura-{ksefNumber}.pdf");
            });
        })
        .WithTags("Workflows")
        .WithName("get_invoice_pdf");

        // POST /ksef/send/json - xml-js compact format
        app.MapPost("/ksef/send/json", async (HttpContext httpContext) =>
        {
            var pool = httpContext.RequestServices.GetRequiredService<TokenPool>();
            var ctxProvider = httpContext.RequestServices.GetRequiredService<ContextProvider>();
            var config = httpContext.RequestServices.GetRequiredService<IConfiguration>();
            var httpClientFactory = httpContext.RequestServices.GetRequiredService<IHttpClientFactory>();
            var ksefClient = httpContext.RequestServices.GetRequiredService<IKSeFClient>();
            var cryptoService = httpContext.RequestServices.GetRequiredService<ICryptographyService>();
            var logger = httpContext.RequestServices.GetRequiredService<ILogger<Program>>();

            using var reader = new StreamReader(httpContext.Request.Body, Encoding.UTF8);
            var jsonBody = await reader.ReadToEndAsync(httpContext.RequestAborted);

            if (string.IsNullOrWhiteSpace(jsonBody))
                return Results.Json(ApiResponse.Fail("Empty request body"), statusCode: 400);

            var nip = ContextResolver.ResolveNip(httpContext, ctxProvider, jsonBody);
            if (nip is null)
                return Results.Json(ApiResponse.Fail("Cannot determine NIP. Set X-KSeF-NIP header or include seller NIP in JSON."), statusCode: 400);

            var accessToken = await pool.GetAccessTokenAsync(nip, httpContext.RequestAborted);
            if (accessToken is null)
                return Results.Json(ApiResponse.Fail($"Not authenticated with KSeF for NIP {nip}"), statusCode: 503);

            return await EndpointErrorHandling.Guard(async () =>
            {
                var convertResponse = await PdfService.RequestAsync(httpClientFactory, config,
                    "/json-to-xml", jsonBody, "application/json", httpContext.RequestAborted);
                if ((int)convertResponse.Status is < 200 or >= 300)
                    return Results.Json(ApiResponse.Fail("JSON to XML conversion failed"), statusCode: 400);

                var invoiceXml = Encoding.UTF8.GetString(convertResponse.Body);
                if (ApiKeyAccess.AllowedNips(httpContext) != null)
                    ContextResolver.ResolveNip(httpContext, ctxProvider, invoiceXml);

                // Same code path as POST /ksef/send. This used to call the gateway's own
                // http://localhost:8080/ksef/send without X-Api-Key, so the API-key middleware
                // rejected it with 401 on every request (and it broke on any non-8080 port).
                return await pool.ClearOnRejectionAsync(nip, accessToken,
                    () => SendInvoiceXml(invoiceXml, accessToken, () => pool.DropToken(nip, accessToken), ksefClient, cryptoService, logger, httpContext.RequestAborted));
            }, logger, $"JSON invoice send failed for NIP {nip}");
        })
        .WithTags("Workflows")
        .WithName("send_invoice_json");

        // POST /ksef/invoice - friendly JSON
        app.MapPost("/ksef/invoice", async (HttpContext httpContext) =>
        {
            var pool = httpContext.RequestServices.GetRequiredService<TokenPool>();
            var ctxProvider = httpContext.RequestServices.GetRequiredService<ContextProvider>();
            var ksefClient = httpContext.RequestServices.GetRequiredService<IKSeFClient>();
            var cryptoService = httpContext.RequestServices.GetRequiredService<ICryptographyService>();
            var logger = httpContext.RequestServices.GetRequiredService<ILogger<Program>>();

            InvoiceRequest? invoiceReq;
            string body;
            try
            {
                using var reader = new StreamReader(httpContext.Request.Body, Encoding.UTF8);
                body = await reader.ReadToEndAsync(httpContext.RequestAborted);
                invoiceReq = JsonSerializer.Deserialize<InvoiceRequest>(body,
                    InvoiceJsonOptions);
            }
            catch (JsonException ex)
            {
                var known = ex.Path?.ToLowerInvariant() switch
                {
                    "$.currency" => InvoiceRequestValidator.CurrencyHint,
                    "$.exchangerate" => InvoiceRequestValidator.ExchangeRateHint,
                    _ => new[] { VatRateJsonConverter.ValidationMessage, ExactDecimalConverter.ValidationMessage, XmlTextConverter.ValidationMessage }
                        .FirstOrDefault(message => ex.Message.StartsWith(message, StringComparison.Ordinal))
                };
                return Results.Json(ApiResponse.Fail("Validation failed") with {
                    Errors = new[] { new FieldError(known is not null && ex.Path is not null
                        ? ex.Path.Replace("$.", "").Replace("[", ".").Replace("]", "") : "body",
                        known ?? "Invalid invoice JSON or missing required fields") }
                }, statusCode: 400);
            }

            var errors = InvoiceRequestValidator.Validate(invoiceReq);
            if (errors.Count > 0)
                return Results.Json(ApiResponse.Fail("Validation failed") with { Errors = errors }, statusCode: 400);

            ApiKeyAccess.Authorize(httpContext, invoiceReq!.Seller.Nip);
            var nip = ContextResolver.ResolveNip(httpContext, ctxProvider, body) ?? invoiceReq.Seller.Nip;
            var accessToken = await pool.GetAccessTokenAsync(nip, httpContext.RequestAborted);
            if (accessToken is null)
                return Results.Json(ApiResponse.Fail($"Not authenticated with KSeF for NIP {nip}"), statusCode: 503);

            return await EndpointErrorHandling.Guard(async () =>
            {
                var invoiceXml = InvoiceXmlBuilder.Build(invoiceReq!);
                var invoiceBytes = Encoding.UTF8.GetBytes(invoiceXml);
                logger.LogInformation("Built FA(3) XML ({Size} bytes) for NIP {Nip}", invoiceBytes.Length, nip);

                return await pool.ClearOnRejectionAsync(nip, accessToken,
                    () => SendInvoiceXml(invoiceXml, accessToken, () => pool.DropToken(nip, accessToken), ksefClient, cryptoService, logger, httpContext.RequestAborted));
            }, logger, $"Invoice send failed for NIP {nip}");
        })
        .WithTags("Workflows")
        .WithName("send_invoice_friendly")
        .Accepts<InvoiceRequest>("application/json");

        // GET /ksef/contexts - list configured contexts and their auth status
        app.MapGet("/ksef/contexts", (
            [FromServices] ContextProvider ctxProvider,
            [FromServices] TokenPool pool,
            HttpContext httpContext) =>
        {
            var contexts = ApiKeyAccess.VisibleContexts(httpContext, ctxProvider).Select(c =>
            {
                var state = pool.GetState(c.Nip);
                return new
                {
                    c.Nip,
                    c.Label,
                    authenticated = state.IsAuthenticated,
                    tokenExpiresAt = state.AccessTokenExpiresAt,
                    isDefault = c.Nip == ApiKeyAccess.DefaultNip(httpContext, ctxProvider)
                };
            });
            return Results.Json(ApiResponse.Ok(contexts));
        })
        .WithTags("System")
        .WithName("list_contexts");
    }

    // KSeF decides who may read an invoice; the number's NIP only picks a context when the request names none.
    private static string ResolveReaderNip(HttpContext httpContext, ContextProvider provider, string ksefNumber)
    {
        EndpointMapper.RequireNumber(ksefNumber);
        if (ContextResolver.ResolveNip(httpContext, provider) is { } nip)
            return nip;
        nip = ksefNumber.Split('-')[0];
        ApiKeyAccess.Authorize(httpContext, nip);
        return nip;
    }

    /// <summary>
    /// Shared logic: encrypt + send XML invoice via online session.
    /// </summary>
    private static async Task<IResult> SendInvoiceXml(
        string invoiceXml,
        string accessToken,
        Action dropToken,
        IKSeFClient ksefClient,
        ICryptographyService cryptoService,
        ILogger logger,
        CancellationToken ct,
        TimeProvider? timeProvider = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        return await EndpointErrorHandling.Guard(async () =>
        {
            var invoiceBytes = Encoding.UTF8.GetBytes(invoiceXml);
            EncryptionData encryptionData;
            try { encryptionData = cryptoService.GetEncryptionData(); }
            catch (InvalidOperationException) when (!cryptoService.IsWarmedUp()) { throw new KsefKeysUnavailableException(); }

            var openReq = OpenOnlineSessionRequestBuilder
                .Create()
                .WithFormCode(systemCode: "FA (3)", schemaVersion: "1-0E", value: "FA")
                .WithEncryption(
                    encryptedSymmetricKey: encryptionData.EncryptionInfo.EncryptedSymmetricKey,
                    initializationVector: encryptionData.EncryptionInfo.InitializationVector,
                    publicKeyId: encryptionData.EncryptionInfo.PublicKeyId)
                .Build();

            var session = await ksefClient.OpenOnlineSessionAsync(openReq, accessToken, cancellationToken: ct);
            logger.LogInformation("Session opened: {Ref}", session.ReferenceNumber);

            try
            {
                var encrypted = cryptoService.EncryptBytesWithAES256(
                    invoiceBytes, encryptionData.CipherKey, encryptionData.CipherIv);
                var invoiceMeta = cryptoService.GetMetaData(invoiceBytes);
                var encryptedMeta = cryptoService.GetMetaData(encrypted);

                var sendReq = SendInvoiceOnlineSessionRequestBuilder
                    .Create()
                    .WithInvoiceHash(invoiceMeta.HashSHA, invoiceMeta.FileSize)
                    .WithEncryptedDocumentHash(encryptedMeta.HashSHA, encryptedMeta.FileSize)
                    .WithEncryptedDocumentContent(Convert.ToBase64String(encrypted))
                    .Build();

                SendInvoiceResponse sendResult;
                try
                {
                    sendResult = await ksefClient.SendOnlineSessionInvoiceAsync(
                        sendReq, session.ReferenceNumber, accessToken, ct);
                    if (string.IsNullOrWhiteSpace(sendResult?.ReferenceNumber))
                        return Unknown("KSeF did not provide an invoice reference", null);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested && ex is not KsefCircuitBreakerOpenException
                    && !(ex is KsefApiException api && (int)api.StatusCode is >= 400 and < 500 and not 408))
                {
                    logger.LogWarning(ex, "KSeF did not confirm the submission in session {Ref}", session.ReferenceNumber);
                    return Unknown("KSeF did not confirm the invoice submission", null);
                }

                IResult Unknown(string reason, string? invoiceReferenceNumber) => Results.Json(ApiResponse.Fail(
                    $"{reason}; acceptance is unknown. Check status before resending.",
                    new { status = "unknown", sessionReferenceNumber = session.ReferenceNumber, invoiceReferenceNumber }),
                    statusCode: 502);

                timeProvider ??= TimeProvider.System;
                delay ??= (duration, token) => Task.Delay(duration, timeProvider, token);
                var timeout = TimeSpan.FromSeconds(60);
                var started = timeProvider.GetTimestamp();
                using var deadline = new CancellationTokenSource(timeout, timeProvider);
                using var polling = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);
                var pause = TimeSpan.FromSeconds(2);
                try
                {
                    while (true)
                    {
                        var remaining = timeout - timeProvider.GetElapsedTime(started);
                        if (remaining <= TimeSpan.Zero)
                            break;
                        await delay(remaining < pause ? remaining : pause, polling.Token);
                        pause = TimeSpan.FromSeconds(2);
                        if (timeProvider.GetElapsedTime(started) >= timeout)
                            break;

                        SessionInvoice invoiceStatus;
                        try
                        {
                            invoiceStatus = await ksefClient.GetSessionInvoiceAsync(
                                session.ReferenceNumber, sendResult.ReferenceNumber, accessToken, polling.Token);
                        }
                        catch (Exception ex) when (!ct.IsCancellationRequested
                            && !(ex is OperationCanceledException && deadline.IsCancellationRequested))
                        {
                            logger.LogWarning(ex, "Could not read the invoice status in session {Ref}", session.ReferenceNumber);
                            if (ex is KsefApiException { StatusCode: System.Net.HttpStatusCode.Unauthorized })
                                dropToken();
                            if (ex is KsefRateLimitException limited && limited.RecommendedDelay > pause)
                                pause = limited.RecommendedDelay;
                            // No further attempt fits before the deadline when Retry-After reaches past it.
                            var transient = ex is KsefRateLimitException
                                ? pause < timeout - timeProvider.GetElapsedTime(started)
                                : ex is KsefCircuitBreakerOpenException || IsTransientStatusFailure(ex);
                            if (transient)
                                continue;
                            return Unknown("KSeF invoice status could not be read", sendResult.ReferenceNumber);
                        }
                        ct.ThrowIfCancellationRequested();
                        if (timeProvider.GetElapsedTime(started) >= timeout)
                            break;

                        // Invoice status codes, not session status codes:
                        // KSeF OpenAPI: SessionInvoiceStatusResponse.status.
                        switch (invoiceStatus?.Status?.Code)
                        {
                            case null:
                            case 100: // Accepted for processing
                            case 150: // Processing
                                continue;
                            case 200:
                                if (string.IsNullOrWhiteSpace(invoiceStatus.KsefNumber))
                                    continue;
                                return Results.Json(ApiResponse.Ok(new
                                {
                                    ksefNumber = invoiceStatus.KsefNumber,
                                    status = "accepted",
                                    statusDescription = invoiceStatus.Status.Description,
                                    sessionReferenceNumber = session.ReferenceNumber,
                                    invoiceReferenceNumber = sendResult.ReferenceNumber
                                }));
                            // Only documented failures: the client resends after "rejected".
                            case 405 or 410 or 415 or 430 or 435 or 440 or 450 or 500 or 550:
                                var rejection = new Dictionary<string, object?>
                                {
                                    ["status"] = "rejected",
                                    ["code"] = invoiceStatus.Status.Code,
                                    ["sessionReferenceNumber"] = session.ReferenceNumber,
                                    ["invoiceReferenceNumber"] = sendResult.ReferenceNumber
                                };
                                if (invoiceStatus.Status.Code == 440)
                                    foreach (var key in new[] { "originalKsefNumber", "originalSessionReferenceNumber" })
                                        if (invoiceStatus.Status.Extensions?.TryGetValue(key, out var original) == true)
                                            rejection[key] = original;
                                return Results.Json(ApiResponse.Fail(
                                    $"KSeF rejected invoice (status {invoiceStatus.Status.Code}): {invoiceStatus.Status.Description}",
                                    rejection), statusCode: 502);
                            default:
                                logger.LogWarning("Unknown KSeF invoice status {Code} in session {Ref}",
                                    invoiceStatus.Status.Code, session.ReferenceNumber);
                                continue;
                        }
                    }
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested && !ct.IsCancellationRequested)
                {
                    // Only our polling deadline becomes a timeout response. Caller cancellation propagates.
                }

                ct.ThrowIfCancellationRequested();
                return Unknown("KSeF invoice status timeout after 60 seconds", sendResult.ReferenceNumber);
            }
            finally
            {
                try
                {
                    // Not linked to the caller: the session is closed after a disconnect too.
                    using var closing = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    await ksefClient.CloseOnlineSessionAsync(session.ReferenceNumber, accessToken, closing.Token);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Could not close KSeF session {Ref}", session.ReferenceNumber);
                    if (ex is KsefApiException { StatusCode: System.Net.HttpStatusCode.Unauthorized })
                        dropToken();
                }
            }
        }, logger, "Invoice send failed");
    }

    private static bool IsTransientStatusFailure(Exception ex) => ex is KsefApiException api
        ? (int)api.StatusCode is < 400 or >= 500
        : ex is HttpRequestException or IOException or TimeoutException or OperationCanceledException or JsonException
            // The SDK wraps unreadable responses, including JSON null.
            or InvalidOperationException { InnerException: IOException or JsonException or InvalidOperationException };
}
