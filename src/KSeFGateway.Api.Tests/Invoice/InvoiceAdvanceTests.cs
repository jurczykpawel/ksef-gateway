using System.Text.Json.Nodes;
using System.Xml.Linq;
using KSeFGateway.Api.Invoice;
using static KSeFGateway.Api.Tests.Invoice.InvoiceSpecialRatesTests;

namespace KSeFGateway.Api.Tests.Invoice;

public class InvoiceAdvanceTests
{
    private static readonly XNamespace Ns = "http://crd.gov.pl/wzor/2025/06/25/13775/";
    private const string KsefNumber = "1234567890-20260901-123456789ABC-12";

    private static JsonObject Order(string type, string field, string value, string items = """
        [{"name":"Kitchen","quantity":1,"unitPrice":10000,"vatRate":23}]
        """)
    {
        var json = Input();
        json["type"] = type;
        json["items"] = JsonNode.Parse(items);
        json[field] = JsonNode.Parse(value);
        return json;
    }

    private static XElement Build(JsonObject json)
    {
        Assert.Empty(InvoiceRequestValidator.Validate(Read(json)));
        var xml = InvoiceXmlBuilder.Build(Read(json));
        Assert.Empty(InvoiceXsdValidationTests.ValidateXml(xml));
        return XDocument.Parse(xml).Root!.Element(Ns + "Fa")!;
    }

    private static string? Text(XElement parent, string name) => parent.Element(Ns + name)?.Value;

    [Fact]
    public void Advance_MatchesMinistrySampleAmountsAndListsTheOrder()
    {
        // Amounts from the ministry sample: pdf-service/test/fixtures/mf-fa3-advance.xml.
        var fa = Build(Order("ZAL", "advance", """[{"vatRate":23,"gross":20000}]""", """
            [{"name":"Flat","quantity":1,"unitPrice":300000,"vatRate":23},{"name":"Extras","quantity":1,"unitPrice":5000,"vatRate":23}]
            """));
        Assert.Equal(("16260.16", "3739.84", "20000.00"), (Text(fa, "P_13_1"), Text(fa, "P_14_1"), Text(fa, "P_15")));
        Assert.Equal("ZAL", Text(fa, "RodzajFaktury"));
        Assert.Empty(fa.Elements(Ns + "FaWiersz"));
        var order = fa.Element(Ns + "Zamowienie")!;
        Assert.Equal("375150.00", Text(order, "WartoscZamowienia"));
        var lines = order.Elements(Ns + "ZamowienieWiersz").ToList();
        Assert.Equal(2, lines.Count);
        Assert.Equal(new[] { "1", "Flat", "szt.", "1.00", "300000.00", "300000.00", "69000.00", "23" }, lines[0].Elements().Select(e => e.Value));
    }

    [Fact]
    public void Advance_ForOneOfTwoRates_AnnotatesOnlyThePaidRate()
    {
        const string items = """[{"name":"A","quantity":1,"unitPrice":100,"vatRate":23},{"name":"B","quantity":1,"unitPrice":100,"vatRate":"oo"}]""";
        var domestic = Build(Order("ZAL", "advance", """[{"vatRate":23,"gross":12.30}]""", items));
        Assert.Equal(("10.00", "2.30", null), (Text(domestic, "P_13_1"), Text(domestic, "P_14_1"), Text(domestic, "P_13_10")));
        Assert.Equal("2", Text(domestic.Element(Ns + "Adnotacje")!, "P_18"));

        var both = Build(Order("ZAL", "advance", """[{"vatRate":"oo","gross":50},{"vatRate":23,"gross":12.30}]""", items));
        Assert.Equal(("50.00", "62.30"), (Text(both, "P_13_10"), Text(both, "P_15")));
        Assert.Equal("1", Text(both.Element(Ns + "Adnotacje")!, "P_18"));
    }

    [Fact]
    public void Settlement_ChargesTheRemainderAndReferencesAdvances()
    {
        var fa = Build(Order("ROZ", "advanceInvoices", $$"""
            [{"ksefNumber":"{{KsefNumber}}","amounts":[{"vatRate":23,"net":2000,"vat":460}]},
             {"outsideKsef":true,"invoiceNumber":"ZAL/1","amounts":[{"vatRate":23,"net":1000,"vat":230}]}]
            """));
        Assert.Equal(("7000.00", "1610.00", "8610.00"), (Text(fa, "P_13_1"), Text(fa, "P_14_1"), Text(fa, "P_15")));
        Assert.Equal("10000.00", Text(fa.Element(Ns + "FaWiersz")!, "P_11"));
        Assert.Null(fa.Element(Ns + "Zamowienie"));
        var references = fa.Elements(Ns + "FakturaZaliczkowa").ToList();
        Assert.Equal(KsefNumber, Text(references[0], "NrKSeFFaZaliczkowej"));
        Assert.Equal(new[] { "1", "ZAL/1" }, references[1].Elements().Select(e => e.Value));
    }

    [Theory]
    [InlineData("ZAL", "advance", "null", "advance")]
    [InlineData("VAT", "advance", """[{"vatRate":23,"gross":1}]""", "advance")]
    [InlineData("ZAL", "advance", """[{"vatRate":8,"gross":1}]""", "advance.0.vatRate")]
    [InlineData("ZAL", "advance", """[{"vatRate":23,"gross":0}]""", "advance.0")]
    [InlineData("ZAL", "advance", """[{"vatRate":23,"gross":1.001}]""", "advance.0")]
    [InlineData("ZAL", "advance", """[{"vatRate":23,"gross":12300.02}]""", "advance.0.gross")]
    [InlineData("ZAL", "advance", """[{"vatRate":23,"gross":1},{"vatRate":23,"gross":1}]""", "advance.1.vatRate")]
    [InlineData("ZAL", "advance", "[null]", "advance.0")]
    [InlineData("ROZ", "advanceInvoices", "null", "advanceInvoices")]
    [InlineData("VAT", "advanceInvoices", """[{"outsideKsef":true,"invoiceNumber":"Z","amounts":[{"vatRate":23,"net":1,"vat":0}]}]""", "advanceInvoices")]
    [InlineData("ROZ", "advanceInvoices", """[{"ksefNumber":"bad","amounts":[{"vatRate":23,"net":1,"vat":0}]}]""", "advanceInvoices.0")]
    [InlineData("ROZ", "advanceInvoices", """[{"outsideKsef":true,"amounts":[{"vatRate":23,"net":1,"vat":0}]}]""", "advanceInvoices.0")]
    [InlineData("ROZ", "advanceInvoices", """[{"outsideKsef":true,"invoiceNumber":"Z","amounts":[]}]""", "advanceInvoices.0.amounts")]
    [InlineData("ROZ", "advanceInvoices", """[{"outsideKsef":true,"invoiceNumber":"Z","amounts":[{"vatRate":8,"net":1,"vat":0}]}]""", "advanceInvoices.0.amounts.0.vatRate")]
    [InlineData("ROZ", "advanceInvoices", """[{"outsideKsef":true,"invoiceNumber":"Z","amounts":[{"vatRate":23,"net":10000.01,"vat":2300}]}]""", "advanceInvoices")]
    [InlineData("ROZ", "advanceInvoices", """[{"outsideKsef":true,"invoiceNumber":"Z","amounts":[{"vatRate":23,"net":460,"vat":2000}]}]""", "advanceInvoices.0.amounts.0.vat")]
    [InlineData("ROZ", "advanceInvoices", """[{"outsideKsef":true,"invoiceNumber":"Z","amounts":[{"vatRate":23,"net":2460,"vat":0}]}]""", "advanceInvoices.0.amounts.0.vat")]
    [InlineData("ROZ", "advanceInvoices", """[{"outsideKsef":true,"invoiceNumber":"Z","amounts":[{"vatRate":23,"net":2000,"vat":0}]}]""", "advanceInvoices.0.amounts.0.vat")]
    [InlineData("ROZ", "advanceInvoices", """[{"outsideKsef":true,"invoiceNumber":"Z","amounts":[{"vatRate":23,"net":10500,"vat":460}]}]""", "advanceInvoices.0.amounts.0.vat")]
    [InlineData("ROZ", "advanceInvoices", """[{"outsideKsef":true,"invoiceNumber":"Z","amounts":[{"vatRate":23,"net":1000,"vat":230},{"vatRate":23,"net":1000,"vat":230}]}]""", "advanceInvoices.0.amounts.1.vatRate")]
    [InlineData("ROZ", "advanceInvoices", """[{"outsideKsef":true,"invoiceNumber":"Z","amounts":[{"vatRate":23,"net":2000,"vat":460}]},{"outsideKsef":true,"invoiceNumber":"Z","amounts":[{"vatRate":23,"net":2000,"vat":460}]}]""", "advanceInvoices.1")]
    [InlineData("ROZ", "advanceInvoices", """[{"ksefNumber":"1234567890-20260901-123456789ABC-12","amounts":[{"vatRate":23,"net":2000,"vat":460}]},{"ksefNumber":"1234567890-20260901-123456789ABC-12","amounts":[{"vatRate":23,"net":2000,"vat":460}]}]""", "advanceInvoices.1")]
    [InlineData("KOR_ZAL", "advance", "null", "type")]
    public void InvalidAdvanceData_IsRejected(string type, string field, string value, string error)
    {
        var invoice = Read(Order(type, field, value));
        Assert.Contains(InvoiceRequestValidator.Validate(invoice), e => e.Field == error);
        Assert.Throws<ArgumentException>(() => InvoiceXmlBuilder.Build(invoice));
    }

    [Fact]
    public void Advance_OfRoundGrossPrice_AllowsOneGroszOfRounding()
    {
        // 3000 gross has no exact net at 23%: 2439.02 + 560.97 = 2999.99.
        var fa = Build(Order("ZAL", "advance", """[{"vatRate":23,"gross":3000}]""", """[{"name":"A","quantity":1,"unitPrice":2439.02,"vatRate":23}]"""));
        Assert.Equal("3000.00", Text(fa, "P_15"));
    }

    [Fact]
    public void Settlement_AcceptsAnAdvanceOneGroszAboveItsRate()
    {
        // The 3000 gross advance above, next to an unpaid 8% item: 1080.00 - 0.01.
        const string items = """[{"name":"A","quantity":1,"unitPrice":2439.02,"vatRate":23},{"name":"B","quantity":1,"unitPrice":1000,"vatRate":8}]""";
        const string advances = """[{"outsideKsef":true,"invoiceNumber":"Z","amounts":[{"vatRate":23,"net":2439.02,"vat":560.98}]}]""";
        Assert.Equal("1079.99", Text(Build(Order("ROZ", "advanceInvoices", advances, items)), "P_15"));
        // Without the other item nothing is left to settle, so the total must not go below zero.
        Assert.NotEmpty(InvoiceRequestValidator.Validate(Read(Order("ROZ", "advanceInvoices", advances, """[{"name":"A","quantity":1,"unitPrice":2439.02,"vatRate":23}]"""))));
    }

    [Theory]
    [InlineData("""{"outsideKsef":true,"invoiceNumber":"Z","amounts":A}""", """{"outsideKsef":true,"invoiceNumber":"Z ","amounts":A}""")]
    [InlineData("""{"ksefNumber":"1234567890-20260901-123456789ABC-12","amounts":A}""", """{"ksefNumber":"1234567890-20260901-123456-789ABC-12","amounts":A}""")]
    public void Settlement_SameAdvanceWrittenDifferently_IsRejected(string first, string second)
    {
        var advances = $"[{first},{second}]".Replace("A}", """[{"vatRate":23,"net":2000,"vat":460}]}""");
        var error = Assert.Single(InvoiceRequestValidator.Validate(Read(Order("ROZ", "advanceInvoices", advances))));
        Assert.Equal("advanceInvoices.1", error.Field);
    }

    [Fact]
    public void Settlement_AcceptsAdvanceVatRoundedPerLine() =>
        // Other systems may add up VAT per line, a few grosze away from net * rate.
        Assert.Equal("9839.97", Text(Build(Order("ROZ", "advanceInvoices",
            """[{"outsideKsef":true,"invoiceNumber":"Z","amounts":[{"vatRate":23,"net":2000,"vat":460.03}]}]""")), "P_15"));

    [Fact]
    public void Settlement_WithoutAdvanceVat_IsRejected() =>
        // A forgotten amount would otherwise charge the same VAT twice.
        Assert.Throws<System.Text.Json.JsonException>(() => Read(Order("ROZ", "advanceInvoices",
            """[{"outsideKsef":true,"invoiceNumber":"Z","amounts":[{"vatRate":23,"net":1000}]}]""")));

    [Fact]
    public void Settlement_OfFullyPaidOrder_LeavesNothingToPay()
    {
        // 100.01 net + 23.00 VAT, paid in two advances whose VAT was derived from the gross amounts.
        var first = InvoiceTotals.Summary(Read(Order("ZAL", "advance", """[{"vatRate":23,"gross":61.50}]""", Odd)))[0];
        var second = InvoiceTotals.Summary(Read(Order("ZAL", "advance", """[{"vatRate":23,"gross":61.51}]""", Odd)))[0];
        var invoice = Read(Order("ROZ", "advanceInvoices", "[]", Odd)) with
        {
            AdvanceInvoices = [.. new[] { first, second }.Select((t, i) => new AdvanceInvoiceData
            {
                OutsideKsef = true, InvoiceNumber = $"ZAL/{i}", Amounts = [new AdvanceInvoiceAmount { VatRate = 23, Net = t.Net, Vat = t.Vat }]
            })]
        };
        Assert.Empty(InvoiceRequestValidator.Validate(invoice));
        var xml = InvoiceXmlBuilder.Build(invoice);
        Assert.Empty(InvoiceXsdValidationTests.ValidateXml(xml));
        Assert.Equal("0.00", Text(XDocument.Parse(xml).Root!.Element(Ns + "Fa")!, "P_15"));
    }

    private const string Odd = """[{"name":"Odd","quantity":1,"unitPrice":100.01,"vatRate":23}]""";

    [Theory]
    [InlineData("invoice-advance.json")]
    [InlineData("invoice-settlement.json")]
    public void Examples_BuildValidInvoices(string file)
    {
        var fa = Build(JsonNode.Parse(File.ReadAllText(Path.Combine(DocsTests.Root, "examples", file)))!.AsObject());
        Assert.Equal(file == "invoice-advance.json" ? "2460.00" : "9840.00", Text(fa, "P_15"));
    }
}
