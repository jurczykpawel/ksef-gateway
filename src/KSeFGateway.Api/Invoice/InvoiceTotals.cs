namespace KSeFGateway.Api.Invoice;

public record RateTotal(VatRate Rate, decimal Net, decimal Vat)
{
    public decimal Gross => Net + Vat;
}

/// <summary>Amounts per VAT rate, in the FA(3) order of the P_13 fields.</summary>
public static class InvoiceTotals
{
    private static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    internal static decimal VatInPln(RateTotal total, decimal exchangeRate) => Round(total.Vat * exchangeRate);

    public static decimal LineNet(InvoiceItem item) => Round(item.Quantity * item.UnitPrice - (item.Discount ?? 0m));

    public static decimal LineVat(InvoiceItem item) => Round(LineNet(item) * item.VatRate.Percentage / 100m);

    /// <summary>Full value of the items: VAT is calculated once per rate, from the sum of rounded net lines.</summary>
    public static List<RateTotal> Items(InvoiceRequest invoice) => Order(invoice.Items.GroupBy(i => i.VatRate).Select(g =>
    {
        var net = g.Sum(LineNet);
        return new RateTotal(g.Key, net, Round(net * g.Key.Percentage / 100m));
    }));

    /// <summary>What the invoice itself documents: the payment (ZAL), the remainder (ROZ) or the items.</summary>
    public static List<RateTotal> Summary(InvoiceRequest invoice) => invoice.Type switch
    {
        // Art. 106f(1)(3) of the VAT Act: tax = payment * rate / (100 + rate).
        "ZAL" => Order(invoice.Advance!.Select(a =>
        {
            var vat = Round(a.Gross * a.VatRate.Percentage / (100m + a.VatRate.Percentage));
            return new RateTotal(a.VatRate, a.Gross - vat, vat);
        })),
        // Art. 106f(3): net and tax are reduced by the amounts shown on the advance invoices.
        "ROZ" => Items(invoice).Select(total =>
        {
            var paid = invoice.AdvanceInvoices!.SelectMany(i => i.Amounts).Where(a => a.VatRate == total.Rate).ToList();
            return total with { Net = total.Net - paid.Sum(a => a.Net), Vat = total.Vat - paid.Sum(a => a.Vat) };
        }).ToList(),
        _ => Items(invoice)
    };

    private static List<RateTotal> Order(IEnumerable<RateTotal> totals) => totals
        .OrderBy(t => t.Rate.SummarySuffix == "10").ThenBy(t => t.Rate.SummarySuffix, StringComparer.Ordinal).ToList();
}
