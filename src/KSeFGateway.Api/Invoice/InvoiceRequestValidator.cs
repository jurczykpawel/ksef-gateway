using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;

namespace KSeFGateway.Api.Invoice;

public record FieldError(string Field, string Message);

public static class InvoiceRequestValidator
{
    internal const string CurrencyHint = "Use a currency code accepted by FA(3), three uppercase letters, e.g. PLN or EUR";
    internal const string ExchangeRateHint = "Enter PLN per unit of invoice currency as a positive number with up to 16 digits before the decimal point and 6 decimal places";

    // TNumerKSeF pattern from the official FA(3) XSD, anchored for whole-string validation.
    private const string KsefNumberPattern = @"\A([1-9]((\d[1-9])|([1-9]\d))\d{7}|M\d{9}|[A-Z]{3}\d{7})-"
        + @"(20[2-9][0-9]|2[1-9][0-9]{2}|[3-9][0-9]{3})(0[1-9]|1[0-2])(0[1-9]|[1-2][0-9]|3[0-1])-"
        + @"([0-9A-F]{6})-?([0-9A-F]{6})-([0-9A-F]{2})\z";

    // Exact FA(3) TKodyKrajowUE and KodyKrajow_v10-0E TKodKraju dictionaries.
    private static readonly HashSet<string> EuCodes = new("AT BE BG CY CZ DK EE FI FR DE EL HR HU IE IT LV LT LU MT NL PL PT RO SK SI ES SE XI".Split(' '), StringComparer.Ordinal);
    private static readonly HashSet<string> CountryCodes = new("AF AX AL DZ AD AO AI AQ AG AN SA AR AM AW AU AT AZ BS BH BD BB BE BZ BJ BM BT BY BO BQ BA BW BR BN IO BG BF BI XC CL CN HR CW CY TD ME DK DM DO DJ EG EC ER EE ET FK FJ PH FI FR TF GA GM GH GI GR GD GL GE GU GG GY GF GP GT GN GQ GW HT ES HN HK IN ID IQ IR IE IS IL JM JP YE JE JO KY KH CM CA QA KZ KE KG KI CO KM CG CD KP XK CR CU KW LA LS LB LR LY LI LT LV LU MK MG YT MO MW MV MY ML MT MP MA MQ MR MU MX XL FM UM MD MC MN MS MZ MM NA NR NP NL DE NE NG NI NU NF NO NC NZ PS OM PK PW PA PG PY PE PN PF PL GS PT PR CF CZ KR ZA RE RU RO RW EH BL KN LC MF VC SV WS AS SM SN RS SC SL SG SK SI SO LK PM US SZ SD SS SR SJ SH SY CH SE TJ TH TW TZ TG TK TO TT TN TR TM TV UG UA UY UZ VU WF VA HU VE GB VN IT TL CI BV CX IM SX CK VI VG HM CC MH FO SB ST TC ZM CV ZW AE XI".Split(' '), StringComparer.Ordinal);

    // FA(3) TKodWaluty.
    private static readonly HashSet<string> CurrencyCodes = new("AED AFN ALL AMD ANG AOA ARS AUD AWG AZN BAM BBD BDT BGN BHD BIF BMD BND BOB BOV BRL BSD BTN BWP BYN BZD CAD CDF CHE CHF CHW CLF CLP CNY COP COU CRC CUC CUP CVE CZK DJF DKK DOP DZD EGP ERN ETB EUR FJD FKP GBP GEL GGP GHS GIP GMD GNF GTQ GYD HKD HNL HRK HTG HUF IDR ILS IMP INR IQD IRR ISK JEP JMD JOD JPY KES KGS KHR KMF KPW KRW KWD KYD KZT LAK LBP LKR LRD LSL LYD MAD MDL MGA MKD MMK MNT MOP MRU MUR MVR MWK MXN MXV MYR MZN NAD NGN NIO NOK NPR NZD OMR PAB PEN PGK PHP PKR PLN PYG QAR RON RSD RUB RWF SAR SBD SCR SDG SEK SGD SHP SLL SOS SRD SSP STN SVC SYP SZL THB TJS TMT TND TOP TRY TTD TWD TZS UAH UGX USD USN UYI UYU UYW UZS VES VND VUV WST XAF XAG XAU XBA XBB XBC XBD XCD XCG XDR XOF XPD XPF XPT XSU XUA XXX YER ZAR ZMW ZWL".Split(' '), StringComparer.Ordinal);

    private static bool IsEuVatNumber(string? value) => value is { Length: >= 3 and <= 14 }
        && EuCodes.Contains(value[..2]) && Regex.IsMatch(value[2..], @"\A[\dA-Z+*]{1,12}\z");

    public static List<FieldError> Validate(InvoiceRequest? invoice)
    {
        var errors = new List<FieldError>();
        void Required(string? value, string field)
        {
            if (string.IsNullOrWhiteSpace(value)) errors.Add(new(field, "Required"));
        }
        void Date(string? value, string field)
        {
            if (!DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                errors.Add(new(field, "Expected a valid date in YYYY-MM-DD format"));
        }
        void Party(string field, string? nip, string? name, AddressData? address, bool checkNip = true)
        {
            if (checkNip && (nip is null || nip.Length != 10 || nip.Any(c => c < '0' || c > '9')))
                errors.Add(new(field + ".nip", "Expected 10 ASCII digits"));
            Required(name, field + ".name");
            if (address is null) errors.Add(new(field + ".address", "Required"));
            else
            {
                Required(address.Street, field + ".address.street");
                Required(address.City, field + ".address.city");
                Required(address.Country, field + ".address.country");
            }
        }
        if (invoice is null) return [new("body", "Invoice is required")];
        Required(invoice.InvoiceNumber, "invoiceNumber");
        Date(invoice.IssueDate, "issueDate");
        Date(invoice.SaleDate, "saleDate");
        if (invoice.Currency is null || !CurrencyCodes.Contains(invoice.Currency))
            errors.Add(new("currency", CurrencyHint));
        else if (invoice.Currency == "PLN")
        {
            if (invoice.ExchangeRate != null) errors.Add(new("exchangeRate", "Omit exchangeRate for PLN invoices"));
        }
        else if (invoice.ExchangeRate is { } rate)
        {
            if (rate <= 0 || rate >= 1e16m || decimal.Round(rate, 6) != rate)
                errors.Add(new("exchangeRate", ExchangeRateHint));
        }
        else if (invoice.Items?.Any(item => item?.VatRate.Percentage > 0) == true)
            errors.Add(new("exchangeRate", "Required for foreign currency invoices with VAT. " + ExchangeRateHint));
        if (invoice.Payment is { } payment)
        {
            if (payment.Date is { } paymentDate)
            {
                Date(paymentDate, "payment.date");
                // FA(3) TData; ISO dates compare as text.
                if (string.CompareOrdinal(paymentDate, "2016-07-01") < 0 || string.CompareOrdinal(paymentDate, "2050-01-01") > 0)
                    errors.Add(new("payment.date", "FA(3) accepts dates from 2016-07-01 to 2050-01-01"));
            }
            else if (payment.Paid)
                errors.Add(new("payment.date", "Required when paid is true (the default): add the payment date as YYYY-MM-DD, or set paid to false"));
            if (string.Equals(payment.Method, "other", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(payment.MethodDescription) || payment.MethodDescription.Length > 256
                    || !IsXmlText(payment.MethodDescription))
                    errors.Add(new("payment.methodDescription", "Required for method other: describe it in 1–256 characters, without control characters"));
            }
            else if (!InvoiceXmlBuilder.PaymentMethodMap.ContainsKey(payment.Method ?? ""))
                errors.Add(new("payment.method", "Supported methods: transfer, cash, card, other, bon, check, credit, mobile"));
        }
        if (invoice.Seller is null) errors.Add(new("seller", "Required"));
        else Party("seller", invoice.Seller.Nip, invoice.Seller.Name, invoice.Seller.Address);
        if (invoice.Buyer is null) errors.Add(new("buyer", "Required"));
        else
        {
            var buyer = invoice.Buyer;
            Party("buyer", buyer.Nip, buyer.Name, buyer.Address, checkNip: buyer.Nip is not null);
            var identities = (buyer.Nip is not null ? 1 : 0) + (buyer.EuVatNumber is not null ? 1 : 0)
                + (buyer.TaxId is not null ? 1 : 0) + (buyer.NoId ? 1 : 0);
            if (identities != 1)
                errors.Add(new("buyer", "Provide exactly one of nip, euVatNumber, taxId or noId=true"));
            if (buyer.EuVatNumber is not null && !IsEuVatNumber(buyer.EuVatNumber))
                errors.Add(new("buyer.euVatNumber", "Expected an FA(3) EU prefix (including EL and XI) followed by 1–12 uppercase letters, digits, + or *"));
            if (buyer.TaxId is not null && (string.IsNullOrWhiteSpace(buyer.TaxId) || buyer.TaxId.Length > 50))
                errors.Add(new("buyer.taxId", "Expected a tax identifier of 1–50 characters"));
            if (buyer.Address is { } address && !CountryCodes.Contains(address.Country ?? ""))
                errors.Add(new("buyer.address.country", "Expected a country code from FA(3) KodyKrajow"));
            // The 0 WDT annotation describes an intra-community supply of goods.
            if (invoice.Items?.Any(item => item?.VatRate.Value == "0 WDT") == true && !IsEuVatNumber(buyer.EuVatNumber))
                errors.Add(new("buyer.euVatNumber", "0 WDT requires an EU buyer identified by euVatNumber"));
            if (buyer.Nip is null && invoice.Items?.Any(item => item?.VatRate.Value == "oo") == true)
                errors.Add(new("buyer.nip", "oo (domestic reverse charge) requires a buyer identified by nip"));
        }
        if (invoice.Type == "KOR")
        {
            Required(invoice.CorrectionReason, "correctionReason");
            if (invoice.CorrectedInvoice is not { } corrected) errors.Add(new("correctedInvoice", "Required for KOR"));
            else
            {
                Date(corrected.IssueDate, "correctedInvoice.issueDate");
                Required(corrected.InvoiceNumber, "correctedInvoice.invoiceNumber");
                if (corrected.OutsideKsef ? corrected.KsefNumber is not null :
                    corrected.KsefNumber is null || !Regex.IsMatch(corrected.KsefNumber, KsefNumberPattern))
                    errors.Add(new("correctedInvoice.ksefNumber", "Provide a valid KSeF number OR outsideKsef=true, exclusively"));
            }
        }
        else if (invoice.CorrectedInvoice is not null || invoice.CorrectionReason is not null)
            errors.Add(new("type", "Correction data requires type KOR"));
        if (invoice.Type is not ("VAT" or "KOR" or "ZAL" or "ROZ" or "UPR"))
            errors.Add(new("type", "Supported types: VAT, KOR, ZAL, ROZ, UPR. Send KOR_ZAL and KOR_ROZ as raw XML"));
        if (invoice.Items?.Any(item => item?.VatRate.Value == "zw") == true)
            Required(invoice.ExemptionBasis, "exemptionBasis");
        if (invoice.Items is null || invoice.Items.Count == 0) errors.Add(new("items", "At least one item is required"));
        else for (var i = 0; i < invoice.Items.Count; i++)
        {
            var field = $"items.{i}";
            var item = invoice.Items[i];
            if (item is null) { errors.Add(new(field, "Required")); continue; }
            Required(item.Name, field + ".name");
            if (item.Quantity == 0 || (invoice.Type != "KOR" && item.Quantity < 0)) errors.Add(new(field + ".quantity", "Must be nonzero (and positive unless type is KOR)"));
            if (invoice.Type != "KOR" && item.UnitPrice < 0) errors.Add(new(field + ".unitPrice", "Cannot be negative"));
            if (decimal.Round(item.Quantity, 6) != item.Quantity)
                errors.Add(new(field + ".quantity", "Expected at most 6 decimal places"));
            if (decimal.Round(item.UnitPrice, 8) != item.UnitPrice)
                errors.Add(new(field + ".unitPrice", "Expected at most 8 decimal places"));
            if (Math.Abs(item.Quantity) >= 1e16m) errors.Add(new(field + ".quantity", "Expected at most 16 digits before the decimal point"));
            if (Math.Abs(item.UnitPrice) >= 1e14m) errors.Add(new(field + ".unitPrice", "Expected at most 14 digits before the decimal point"));
            // The double only keeps the decimal product from overflowing; up to 2e14 all its 14 decimal places fit exactly.
            if (Math.Abs((double)item.Quantity * (double)item.UnitPrice) >= 2e14 || Math.Abs(item.Quantity * item.UnitPrice) >= 1e14m)
            {
                errors.Add(new(field, "Quantity times unit price must be below 100000000000000"));
                continue;
            }
            if (item.Discount is { } discount)
            {
                if (discount < 0) errors.Add(new(field + ".discount", "Cannot be negative"));
                if (decimal.Round(discount, 2) != discount)
                    errors.Add(new(field + ".discount", "Expected at most 2 decimal places"));
                // Zero is equivalent to omitting the discount, including on signed KOR lines.
                if (discount > 0 && discount > item.Quantity * item.UnitPrice)
                    errors.Add(new(field + ".discount", "Cannot exceed quantity times unit price"));
            }
            if (item.VatRate.SummarySuffix is null) errors.Add(new(field + ".vatRate", VatRateJsonConverter.ValidationMessage));
        }
        ValidateAdvances(invoice, errors);
        // Check the FA(3) amount limit before multiplying, then again after rounding to grosz.
        if (errors.Count == 0 && invoice.ExchangeRate is { } exchangeRate &&
            InvoiceTotals.Summary(invoice).Any(t => Math.Abs(t.Vat) > 1e16m / exchangeRate ||
                Math.Abs(InvoiceTotals.VatInPln(t, exchangeRate)) >= 1e16m))
            errors.Add(new("exchangeRate", "Check the rate and amounts. VAT in PLN must have at most 16 digits before the decimal point"));
        return errors;
    }

    private static bool IsXmlText(string text)
    {
        try { XmlConvert.VerifyXmlChars(text); return true; }
        catch (XmlException) { return false; }
    }

    private static void ValidateAdvances(InvoiceRequest invoice, List<FieldError> errors)
    {
        if ((invoice.Type == "ZAL") != (invoice.Advance is { Count: > 0 }))
            errors.Add(new("advance", "Required for ZAL (the payment received, one entry per VAT rate) and only allowed there"));
        if ((invoice.Type == "ROZ") != (invoice.AdvanceInvoices is { Count: > 0 }))
            errors.Add(new("advanceInvoices", "Required for ROZ and only allowed there"));
        if (invoice.Type == "ZAL" && invoice.Items?.Any(i => i?.Discount is > 0) == true)
            errors.Add(new("advance", "FA(3) orders have no discount field: give unit prices after the discount"));
        // Amounts are compared with the items, so those must be valid first.
        if (errors.Count > 0 || invoice.Type is not ("ZAL" or "ROZ")) return;

        var ordered = InvoiceTotals.Items(invoice).ToDictionary(t => t.Rate, t => t.Gross);
        void Amount(string field, VatRate rate, params decimal[] amounts)
        {
            if (!ordered.ContainsKey(rate)) errors.Add(new(field + ".vatRate", "This VAT rate is not used by any item"));
            if (amounts[0] <= 0 || amounts.Any(a => a < 0 || decimal.Round(a, 2) != a))
                errors.Add(new(field, "Amounts must be positive, with at most 2 decimal places"));
        }

        if (invoice.Type == "ZAL")
        {
            for (var i = 0; i < invoice.Advance!.Count; i++)
            {
                var field = $"advance.{i}";
                if (invoice.Advance[i] is not { } advance) { errors.Add(new(field, "Required")); continue; }
                Amount(field, advance.VatRate, advance.Gross);
                if (invoice.Advance.Take(i).Any(a => a?.VatRate == advance.VatRate))
                    errors.Add(new(field + ".vatRate", "Give one entry per VAT rate"));
                // A round gross price may have no exact net (3000.00 at 23% gives 2999.99), hence 0.01.
                if (ordered.TryGetValue(advance.VatRate, out var gross) && advance.Gross > gross + 0.01m)
                    errors.Add(new(field + ".gross", "Cannot exceed the gross value of the items at this VAT rate"));
            }
            return;
        }

        // KSeF numbers are valid with and without the inner hyphen.
        static (string?, string?) Number(AdvanceInvoiceData a) => (a.KsefNumber?.Replace("-", ""), a.InvoiceNumber?.Trim());
        if (invoice.AdvanceInvoices!.Count > 100) errors.Add(new("advanceInvoices", "FA(3) allows at most 100 advance invoices"));
        for (var i = 0; i < invoice.AdvanceInvoices.Count; i++)
        {
            var field = $"advanceInvoices.{i}";
            if (invoice.AdvanceInvoices[i] is not { } advance) { errors.Add(new(field, "Required")); continue; }
            if (advance.OutsideKsef
                    ? advance.KsefNumber is not null || string.IsNullOrWhiteSpace(advance.InvoiceNumber)
                    : advance.InvoiceNumber is not null || advance.KsefNumber is null || !Regex.IsMatch(advance.KsefNumber, KsefNumberPattern))
                errors.Add(new(field, "Provide a valid ksefNumber OR outsideKsef=true with invoiceNumber, exclusively"));
            if (invoice.AdvanceInvoices.Take(i).Any(a => a is not null && Number(a) == Number(advance)))
                errors.Add(new(field, "The same advance invoice is listed twice"));
            if (advance.Amounts is not { Count: > 0 }) { errors.Add(new(field + ".amounts", "Required")); continue; }
            for (var j = 0; j < advance.Amounts.Count; j++)
            {
                var amountField = $"{field}.amounts.{j}";
                if (advance.Amounts[j] is not { } amount) { errors.Add(new(amountField, "Required")); continue; }
                Amount(amountField, amount.VatRate, amount.Net, amount.Vat);
                if (advance.Amounts.Take(j).Any(a => a?.VatRate == amount.VatRate))
                    errors.Add(new(amountField + ".vatRate", "Give one entry per VAT rate"));
                if (amount.VatRate.Percentage == 0 && amount.Vat != 0) errors.Add(new(amountField + ".vat", "Must be 0 at this VAT rate"));
                // 0.05 covers advances whose VAT was rounded per line or derived from the gross amount.
                else if (Math.Abs(amount.Vat - amount.Net * amount.VatRate.Percentage / 100m) > 0.05m)
                    errors.Add(new(amountField + ".vat", "Does not match net * rate: copy net and vat from the advance invoice"));
            }
        }
        // One rate may end at -0.01 (see the advance check above), the invoice as a whole may not.
        if (errors.Count == 0 && InvoiceTotals.Summary(invoice) is var rest && (rest.Any(t => t.Gross < -0.01m) || rest.Sum(t => t.Gross) < 0))
            errors.Add(new("advanceInvoices", "Advances cannot exceed the gross value of the items at the same VAT rate"));
    }
}
