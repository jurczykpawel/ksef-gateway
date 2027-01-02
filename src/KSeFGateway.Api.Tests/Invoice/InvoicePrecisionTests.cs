using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using KSeFGateway.Api.Invoice;

namespace KSeFGateway.Api.Tests.Invoice;

/// <summary>Quantities, unit prices and payment data reach the FA(3) XML as given.</summary>
public class InvoicePrecisionTests
{
    private static readonly XNamespace Ns = "http://crd.gov.pl/wzor/2025/06/25/13775/";

    private static InvoiceRequest Invoice(string items, string? payment = null, string type = "VAT", string? advance = null)
    {
        var json = JsonNode.Parse("""
            {"invoiceNumber":"FV/1","issueDate":"2026-03-24","saleDate":"2026-03-24",
             "seller":{"nip":"1234567890","name":"Seller","address":{"street":"ul. A 1","city":"00-001 Warszawa"}},
             "buyer":{"nip":"5265877635","name":"Buyer","address":{"street":"ul. B 2","city":"00-002 Warszawa"}}}
            """)!;
        json["type"] = type;
        json["items"] = JsonNode.Parse(items);
        if (payment != null) json["payment"] = JsonNode.Parse(payment);
        if (advance != null) json["advance"] = JsonNode.Parse(advance);
        return json.Deserialize<InvoiceRequest>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    }

    private static string Item(string quantity, string unitPrice) =>
        $$"""{"name":"Item","quantity":{{quantity}},"unitPrice":{{unitPrice}},"vatRate":23}""";

    private const string CheeseAndPrints = """
        [{"name":"Cheese","unit":"kg","quantity":0.125,"unitPrice":48.90,"vatRate":23},
         {"name":"Prints","quantity":1000,"unitPrice":0.004,"vatRate":23}]
        """;

    private static XElement ValidFa(InvoiceRequest invoice)
    {
        Assert.Empty(InvoiceRequestValidator.Validate(invoice));
        var xml = InvoiceXmlBuilder.Build(invoice);
        Assert.Empty(InvoiceXsdValidationTests.ValidateXml(xml));
        return XDocument.Parse(xml).Root!.Element(Ns + "Fa")!;
    }

    private static string[] Values(IEnumerable<XElement> rows, string name) => rows.Select(r => r.Element(Ns + name)!.Value).ToArray();

    [Theory]
    [InlineData("ar-EG")] [InlineData("fa-IR")] [InlineData("sv-SE")] [InlineData("pl-PL")]
    public void NegativeExponent_IsReadTheSameInEveryServerCulture(string culture)
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo(culture);
            var row = Assert.Single(ValidFa(Invoice($"[{Item("1000", "4e-3")}]")).Elements(Ns + "FaWiersz"));
            Assert.Equal("4.00", row.Element(Ns + "P_11")!.Value);
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    private static decimal Sum(IEnumerable<string> values) => values.Sum(v => decimal.Parse(v, CultureInfo.InvariantCulture));

    [Fact]
    public void Lines_KeepQuantityAndPrice_AndAddUpToTheSummary()
    {
        var fa = ValidFa(Invoice(CheeseAndPrints));
        var rows = fa.Elements(Ns + "FaWiersz").ToList();

        Assert.Equal(["0.125", "1000.00"], Values(rows, "P_8B"));
        Assert.Equal(["48.90", "0.004"], Values(rows, "P_9A"));
        Assert.Equal(["6.11", "4.00"], Values(rows, "P_11"));
        Assert.Equal(Sum(Values(rows, "P_11")), Sum([fa.Element(Ns + "P_13_1")!.Value]));
        Assert.Equal("12.44", fa.Element(Ns + "P_15")!.Value); // 10.11 + VAT 2.33
    }

    [Fact]
    public void AdvanceOrderLines_KeepQuantityAndPrice()
    {
        var fa = ValidFa(Invoice(CheeseAndPrints, type: "ZAL", advance: """[{"vatRate":23,"gross":10.00}]"""));
        var order = fa.Element(Ns + "Zamowienie")!;
        var rows = order.Elements(Ns + "ZamowienieWiersz").ToList();

        Assert.Equal(["0.125", "1000.00"], Values(rows, "P_8BZ"));
        Assert.Equal(["48.90", "0.004"], Values(rows, "P_9AZ"));
        Assert.Equal(["6.11", "4.00"], Values(rows, "P_11NettoZ"));
        Assert.Equal(Sum(Values(rows, "P_11NettoZ")) + Sum(Values(rows, "P_11VatZ")),
            Sum([order.Element(Ns + "WartoscZamowienia")!.Value]));
    }

    [Theory]
    [InlineData("1", "1.00", "1.00", "1.00")]
    [InlineData("1.00", "100", "1.00", "100.00")]
    [InlineData("2.5", "0.10", "2.50", "0.10")]
    [InlineData("1.50000000", "2.5000000000", "1.50", "2.50")]
    [InlineData("0.000001", "0.00000001", "0.000001", "0.00000001")]
    [InlineData("1234567.123456", "9.12345678", "1234567.123456", "9.12345678")]
    public void Numbers_HaveAtLeastTwoDecimals(string quantity, string unitPrice, string expectedQuantity, string expectedPrice)
    {
        var row = ValidFa(Invoice($"[{Item(quantity, unitPrice)}]")).Element(Ns + "FaWiersz")!;

        Assert.Equal(expectedQuantity, row.Element(Ns + "P_8B")!.Value);
        Assert.Equal(expectedPrice, row.Element(Ns + "P_9A")!.Value);
    }

    [Theory]
    [InlineData("0.0000001", "1", "items.0.quantity")]
    [InlineData("1.1234567", "1", "items.0.quantity")]
    [InlineData("1", "0.000000001", "items.0.unitPrice")]
    [InlineData("1", "33.333333333333336", "items.0.unitPrice")]
    public void TooManyDecimals_AreRejectedWithFieldPath(string quantity, string unitPrice, string field)
    {
        var invoice = Invoice($"[{Item(quantity, unitPrice)}]");

        Assert.Equal(field, Assert.Single(InvoiceRequestValidator.Validate(invoice)).Field);
        Assert.Throws<ArgumentException>(() => InvoiceXmlBuilder.Build(invoice));
    }

    [Theory]
    [InlineData("1e15", "100000000000000.000000001", "0.01", "items.0.unitPrice")]
    [InlineData("1e16", "0.01", "0", "items.0.quantity")]
    [InlineData("1", "1e14", "0", "items.0.unitPrice")]
    [InlineData("1e15", "99999999999999", "0.01", "items.0")]
    [InlineData("1e7", "1e7", "0", "items.0")]
    public void OutOfRangeLine_IsRejectedWithFieldPath(string quantity, string unitPrice, string discount, string field)
    {
        var invoice = Invoice($$"""[{"name":"Item","quantity":{{quantity}},"unitPrice":{{unitPrice}},"discount":{{discount}},"vatRate":23}]""");

        Assert.Contains(field, InvoiceRequestValidator.Validate(invoice).Select(e => e.Field));
    }

    [Theory]
    [InlineData("9999999.999999", "9999999.99999999", "99999999999989.90")] // 99999999999989.90000000000001
    [InlineData("9999999999999999", "0.01", "99999999999999.99")]
    public void LargestLineValue_IsExact(string quantity, string unitPrice, string net)
    {
        var fa = ValidFa(Invoice($"[{Item(quantity, unitPrice)}]"));

        Assert.Equal(net, fa.Element(Ns + "P_13_1")!.Value);
    }

    [Theory]
    [InlineData("2016-07-01", true)]
    [InlineData("2050-01-01", true)]
    [InlineData("2016-06-30", false)]
    [InlineData("2050-01-02", false)]
    public void PaymentDate_FollowsTheSchemaRange(string date, bool valid)
    {
        var invoice = Invoice($"[{Item("1", "100")}]", $$"""{"date":"{{date}}"}""");

        if (valid) ValidFa(invoice);
        else Assert.Equal("payment.date", Assert.Single(InvoiceRequestValidator.Validate(invoice)).Field);
    }

    [Theory]
    [InlineData("""{}""", "payment.date")]
    [InlineData("""{"paid":false,"method":"other","methodDescription":"a\u0001b"}""", "payment.methodDescription")]
    [InlineData("""{"paid":true,"method":"cash"}""", "payment.date")]
    [InlineData("""{"date":"2026-03-24","method":"przelew"}""", "payment.method")]
    [InlineData("""{"date":"2026-03-24","method":""}""", "payment.method")]
    [InlineData("""{"date":"2026-03-24","method":null}""", "payment.method")]
    [InlineData("""{"date":"2026-03-24","method":"other"}""", "payment.methodDescription")]
    [InlineData("""{"paid":false,"method":"other","methodDescription":"  "}""", "payment.methodDescription")]
    public void IncompletePayment_IsRejectedWithFieldPath(string payment, string field)
    {
        var invoice = Invoice($"[{Item("1", "100")}]", payment);

        Assert.Equal(field, Assert.Single(InvoiceRequestValidator.Validate(invoice)).Field);
        Assert.Throws<ArgumentException>(() => InvoiceXmlBuilder.Build(invoice));
    }

    [Fact]
    public void MethodDescription_IsLimitedTo256Characters()
    {
        InvoiceRequest WithLength(int length) => Invoice($"[{Item("1", "100")}]",
            $$"""{"paid":false,"method":"other","methodDescription":"{{new string('a', length)}}"}""");

        ValidFa(WithLength(256));
        Assert.Equal("payment.methodDescription", Assert.Single(InvoiceRequestValidator.Validate(WithLength(257))).Field);
    }

    [Theory]
    [InlineData("transfer", "6")]
    [InlineData("cash", "1")]
    [InlineData("CARD", "2")]
    [InlineData("bon", "3")]
    [InlineData("check", "4")]
    [InlineData("credit", "5")]
    [InlineData("mobile", "7")]
    public void KnownPaymentMethod_UsesItsCode(string method, string code)
    {
        var payment = ValidFa(Invoice($"[{Item("1", "100")}]", $$"""{"date":"2026-03-24","method":"{{method}}"}"""))
            .Element(Ns + "Platnosc")!;

        Assert.Equal(code, payment.Element(Ns + "FormaPlatnosci")!.Value);
    }

    [Theory]
    [InlineData("""{"date":"2026-03-24","method":"other","methodDescription":"Barter"}""", "Barter")]
    [InlineData("""{"paid":false,"method":"Other","methodDescription":"Barter 💳"}""", "Barter 💳")]
    public void OtherMethod_IsWrittenWithItsDescription(string json, string description)
    {
        var payment = ValidFa(Invoice($"[{Item("1", "100")}]", json)).Element(Ns + "Platnosc")!;

        Assert.Equal("1", payment.Element(Ns + "PlatnoscInna")!.Value);
        Assert.Equal(description, payment.Element(Ns + "OpisPlatnosci")!.Value);
        Assert.Null(payment.Element(Ns + "FormaPlatnosci"));
    }

    [Fact]
    public void UnpaidWithoutDate_IsAccepted()
    {
        var payment = ValidFa(Invoice($"[{Item("1", "100")}]", """{"paid":false}""")).Element(Ns + "Platnosc")!;

        Assert.Null(payment.Element(Ns + "Zaplacono"));
        Assert.Equal("6", payment.Element(Ns + "FormaPlatnosci")!.Value);
    }
}
