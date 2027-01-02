using System.Text.Json.Serialization;

namespace KSeFGateway.Api.Models;

// Successful answers, named so that the OpenAPI document can describe them.
/// <summary>The shape of <see cref="ApiResponse.Ok"/> with the type of its data.</summary>
public record Answer<T>(bool Success, T Data, string? Error) where T : notnull;
// The names are fixed here, so that they do not depend on the serializer options.
public record SentInvoice(
    [property: JsonPropertyName("ksefNumber")] string KsefNumber,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("statusDescription")] string? StatusDescription,
    [property: JsonPropertyName("sessionReferenceNumber")] string SessionReferenceNumber,
    [property: JsonPropertyName("invoiceReferenceNumber")] string InvoiceReferenceNumber);
public record InvoicePage<T>(IEnumerable<T> Invoices, bool HasMore);
public record NewInvoices<T>(IEnumerable<T> Invoices, bool HasMore, DateTimeOffset NextSince);
public record ContextStatus(string Nip, string? Label, bool Authenticated, DateTimeOffset? TokenExpiresAt, bool IsDefault);
public record LicenseStatus(bool Licensed, int? MaxNips, int ActiveNips, string? Email, DateTimeOffset? ExpiresAt);

/// <summary>A client API key gets the contexts only.</summary>
public record GatewayStatus
{
    public int? DiscoveredEndpoints { get; init; }
    public int? ExposedEndpoints { get; init; }
    public string? Mode { get; init; }
    public string? Environment { get; init; }
    public required IEnumerable<ContextStatus> Contexts { get; init; }
    public LicenseStatus? License { get; init; }
}
