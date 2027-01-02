using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using KSeF.Client.Core.Interfaces.Clients;
using KSeFGateway.Api.Invoice;
using KSeFGateway.Api.Tests.Endpoints;
using Microsoft.AspNetCore.TestHost;
using Moq;

namespace KSeFGateway.Api.Tests.Invoice;

public class InvoiceForeignCurrencyTests
{
    private static readonly XNamespace Ns = "http://crd.gov.pl/wzor/2025/06/25/13775/";

    private static JsonObject Example(string name = "foreign-currency") =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(DocsTests.Root, "examples", $"invoice-{name}.json")))!.AsObject();

    private static string ValidXml(JsonObject json)
    {
        var request = json.Deserialize<InvoiceRequest>(JsonSerializerOptions.Web)!;
        Assert.Empty(InvoiceRequestValidator.Validate(request));
        var xml = InvoiceXmlBuilder.Build(request);
        Assert.Empty(InvoiceXsdValidationTests.ValidateXml(xml));
        return xml;
    }

    private static XElement Fa(JsonObject json) => XElement.Parse(ValidXml(json)).Element(Ns + "Fa")!;

    [Fact]
    public void MinistryExample_ShowsVatInBothCurrenciesAndRateOnEveryLine()
    {
        var fa = Fa(Example());
        Assert.Equal("EUR", (string?)fa.Element(Ns + "KodWaluty"));
        Assert.Equal("13560.00", (string?)fa.Element(Ns + "P_13_1"));
        Assert.Equal("3118.80", (string?)fa.Element(Ns + "P_14_1"));
        Assert.Equal("14036.16", (string?)fa.Element(Ns + "P_14_1W"));
        Assert.Equal("16678.80", (string?)fa.Element(Ns + "P_15"));
        Assert.Null(fa.Element(Ns + "KursWalutyZ"));
        var rows = fa.Elements(Ns + "FaWiersz").ToList();
        Assert.Equal(["4060.00", "5000.00", "4500.00"], rows.Select(r => (string?)r.Element(Ns + "P_11")));
        Assert.All(rows, r => Assert.Equal("4.5005", (string?)r.Element(Ns + "KursWaluty")));
    }

    [Fact]
    public void MixedRates_ConvertRoundedVatOncePerRateAndRoundHalfGroszUp()
    {
        var json = Example();
        json["exchangeRate"] = 4.5m;
        json["items"] = JsonNode.Parse("""
            [{"name":"A","quantity":1,"unitPrice":0.03,"vatRate":23},
             {"name":"B","quantity":1,"unitPrice":0.03,"vatRate":23},
             {"name":"C","quantity":1,"unitPrice":10,"vatRate":8},
             {"name":"D","quantity":1,"unitPrice":1,"vatRate":5}]
            """);
        var fa = Fa(json);
        Assert.Equal("0.01", (string?)fa.Element(Ns + "P_14_1"));
        Assert.Equal("0.05", (string?)fa.Element(Ns + "P_14_1W"));
        Assert.Equal("3.60", (string?)fa.Element(Ns + "P_14_2W"));
        Assert.Equal("0.23", (string?)fa.Element(Ns + "P_14_3W"));
        Assert.Equal("11.92", (string?)fa.Element(Ns + "P_15"));
    }

    [Theory]
    [InlineData("advance", "460.00", "2070.23", "2460.00")]
    [InlineData("settlement", "1840.00", "8280.92", "9840.00")]
    [InlineData("correction", "-2.30", "-10.35", "-12.30")]
    public void ConvertedVat_UsesPaymentRemainderOrSignedDifference(string example, string vat, string pln, string gross)
    {
        var json = Example(example);
        json["currency"] = "EUR";
        json["exchangeRate"] = 4.5005m;
        var fa = Fa(json);
        Assert.Equal(vat, (string?)fa.Element(Ns + "P_14_1"));
        Assert.Equal(pln, (string?)fa.Element(Ns + "P_14_1W"));
        Assert.Equal(gross, (string?)fa.Element(Ns + "P_15"));
        if (example == "advance")
        {
            Assert.Equal("4.5005", (string?)fa.Element(Ns + "KursWalutyZ"));
            Assert.Empty(fa.Descendants(Ns + "KursWaluty"));
            Assert.Equal("12300.00", (string?)fa.Descendants(Ns + "WartoscZamowienia").Single());
        }
        else
        {
            Assert.Null(fa.Element(Ns + "KursWalutyZ"));
            Assert.Equal("4.5005", (string?)fa.Element(Ns + "FaWiersz")?.Element(Ns + "KursWaluty"));
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("4.123456")]
    public void OutsideTerritorySale_AcceptsOptionalRateWithoutTax(string? rate)
    {
        var json = Example();
        foreach (var item in json["items"]!.AsArray()) item!["vatRate"] = "np I";
        if (rate == null) json.Remove("exchangeRate");
        else json["exchangeRate"] = JsonNode.Parse(rate);
        var fa = Fa(json);
        Assert.Equal("13560.00", (string?)fa.Element(Ns + "P_13_8"));
        Assert.DoesNotContain(fa.Elements(), e => e.Name.LocalName.StartsWith("P_14_"));
        Assert.All(fa.Elements(Ns + "FaWiersz"), row => Assert.Equal(rate, (string?)row.Element(Ns + "KursWaluty")));
    }

    [Fact]
    public void PlnWithoutRate_MatchesOriginalXmlExceptCreationTime()
    {
        var expected = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Invoice", "Fixtures", "invoice-simple.xml"));
        var actual = ValidXml(Example("simple"));
        Assert.Equal(expected, Regex.Replace(actual, @"<DataWytworzeniaFa>.*?</DataWytworzeniaFa>",
            "<DataWytworzeniaFa>2026-10-25T00:00:00Z</DataWytworzeniaFa>"));
    }

    [Fact]
    public void EveryCurrencyOfTheSchema_IsAccepted()
    {
        var schema = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "Schemas", "schemat_FA(3)_v1-0E.xsd"));
        var codes = schema.Descendants().Single(e => e.Name.LocalName == "simpleType" && (string?)e.Attribute("name") == "TKodWaluty")
            .Descendants().Where(e => e.Name.LocalName == "enumeration").Select(e => (string)e.Attribute("value")!).ToArray();
        Assert.NotEmpty(codes);
        Assert.All(codes, code =>
        {
            var json = Example();
            json["currency"] = code;
            if (code == "PLN") json.Remove("exchangeRate");
            ValidXml(json);
        });
    }

    [Theory]
    [InlineData("EUR", null, "exchangeRate", "PLN")]
    [InlineData("EUR", "null", "exchangeRate", "PLN")]
    [InlineData("USD", "0", "exchangeRate", "positive")]
    [InlineData("EUR", "-1", "exchangeRate", "positive")]
    [InlineData("EUR", "1.1234567", "exchangeRate", "6 decimal places")]
    [InlineData("EUR", "\"4.50\"", "exchangeRate", "positive")]
    [InlineData("EUR", "1.00000000000000000000000000001", "exchangeRate", "6 decimal places")]
    [InlineData("EUR", "1e16", "exchangeRate", "16 digits")]
    [InlineData("EUR", "1e14", "exchangeRate", "VAT")]
    [InlineData("PLN", "1", "exchangeRate", "PLN")]
    [InlineData("pln", null, "currency", "uppercase")]
    [InlineData("EU", null, "currency", "uppercase")]
    [InlineData("XYZ", null, "currency", "FA(3)")]
    [InlineData("EURO", null, "currency", "uppercase")]
    [InlineData("EU1", null, "currency", "uppercase")]
    [InlineData("PŁN", null, "currency", "uppercase")]
    [InlineData(null, null, "currency", "uppercase")]
    public async Task InvalidCurrencyOrRate_Returns400WithFieldAndHint(string? currency, string? rate, string field, string hint)
    {
        var json = Example();
        json["currency"] = currency;
        json["items"]![0]!["vatRate"] = 0;
        if (rate == null) json.Remove("exchangeRate");
        else json["exchangeRate"] = JsonNode.Parse(rate);
        var sdk = new Mock<IKSeFClient>(MockBehavior.Strict);
        await using var app = BoundaryTests.App(sdk, testServer: true);
        await app.StartAsync();
        using var client = app.GetTestClient();
        using var response = await client.PostAsJsonAsync("/ksef/invoice", json);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonObject>();
        var error = Assert.Single(body!["errors"]!.AsArray());
        Assert.Equal(field, (string?)error!["field"]);
        Assert.Contains(hint, (string?)error["message"], StringComparison.OrdinalIgnoreCase);
        sdk.VerifyNoOtherCalls();
    }

    [Fact]
    public void Correction_RoundsNegativeHalfGroszAwayFromZero()
    {
        var json = Example("correction");
        json["currency"] = "EUR";
        json["exchangeRate"] = 4.5m;
        json["items"]![0]!["unitPrice"] = -1;
        json["items"]![0]!["vatRate"] = 5;
        Assert.Equal("-0.23", (string?)Fa(json).Element(Ns + "P_14_3W"));
    }
}
