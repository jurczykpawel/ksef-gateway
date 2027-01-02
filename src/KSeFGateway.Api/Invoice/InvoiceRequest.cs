namespace KSeFGateway.Api.Invoice;

public record InvoiceRequest
{
    public required string InvoiceNumber { get; init; }
    public required string IssueDate { get; init; }          // YYYY-MM-DD
    public string? IssuePlace { get; init; }
    public required string SaleDate { get; init; }            // YYYY-MM-DD
    public string Currency { get; init; } = "PLN";
    public decimal? ExchangeRate { get; init; }               // PLN per unit of the invoice currency
    public string Type { get; init; } = "VAT";               // VAT, KOR, ZAL, ROZ, UPR
    public required SellerData Seller { get; init; }
    public required BuyerData Buyer { get; init; }
    public required List<InvoiceItem> Items { get; init; }
    public string? ExemptionBasis { get; init; }             // Polish statutory basis (P_19A), required for zw
    public CorrectedInvoiceData? CorrectedInvoice { get; init; }
    public string? CorrectionReason { get; init; }
    public PaymentData? Payment { get; init; }
    public List<AdvancePayment>? Advance { get; init; }              // ZAL: payment received, one entry per VAT rate
    public List<AdvanceInvoiceData>? AdvanceInvoices { get; init; }  // ROZ: advance invoices being settled
}

public record AdvancePayment
{
    public required VatRate VatRate { get; init; }
    public required decimal Gross { get; init; }
}

public record AdvanceInvoiceData
{
    public string? KsefNumber { get; init; }
    public bool OutsideKsef { get; init; }
    public string? InvoiceNumber { get; init; }               // required when OutsideKsef
    public required List<AdvanceInvoiceAmount> Amounts { get; init; }
}

public record AdvanceInvoiceAmount
{
    public required VatRate VatRate { get; init; }
    public required decimal Net { get; init; }
    public required decimal Vat { get; init; }
}

public record SellerData
{
    public required string Nip { get; init; }
    public required string Name { get; init; }
    public required AddressData Address { get; init; }
    public string? Email { get; init; }
    public string? Phone { get; init; }
}

public record BuyerData
{
    public string? Nip { get; init; }
    public string? EuVatNumber { get; init; }
    public string? TaxId { get; init; }
    public bool NoId { get; init; }
    public required string Name { get; init; }
    public required AddressData Address { get; init; }
    public string? Email { get; init; }
    public string? Phone { get; init; }
}

public record AddressData
{
    public required string Street { get; init; }
    public required string City { get; init; }
    public string Country { get; init; } = "PL";
}

public record InvoiceItem
{
    public required string Name { get; init; }
    public string Unit { get; init; } = "szt.";
    public required decimal Quantity { get; init; }
    public required decimal UnitPrice { get; init; }
    public decimal? Discount { get; init; }                // Net discount for the entire line, at most 2 decimal places
    public required VatRate VatRate { get; init; }           // 23, 8, 5, 0 (domestic), 0 WDT, 0 EX, zw, np (= np I), np I, np II, oo
}

public record PaymentData
{
    public bool Paid { get; init; } = true;
    public string? Date { get; init; }                        // YYYY-MM-DD
    public string Method { get; init; } = "transfer";         // transfer, cash, card, other, bon, check, credit, mobile
    public string? MethodDescription { get; init; }           // Required for other, up to 256 characters
}

public record CorrectedInvoiceData
{
    public required string IssueDate { get; init; }
    public required string InvoiceNumber { get; init; }
    public string? KsefNumber { get; init; }
    public bool OutsideKsef { get; init; }
}
