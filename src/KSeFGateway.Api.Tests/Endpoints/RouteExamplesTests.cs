using System.Collections;
using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using KSeF.Client.Core.Exceptions;
using KSeF.Client.Core.Interfaces.Clients;
using KSeF.Client.Core.Models;
using KSeF.Client.Core.Models.Invoices;
using KSeF.Client.Core.Models.Sessions;
using KSeF.Client.Core.Models.Sessions.OnlineSession;
using KSeFGateway.Api.Auth;
using KSeFGateway.Api.Discovery;
using KSeFGateway.Api.Endpoints;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using GatewayHost = KSeFGateway.Api.Tests.Endpoints.HostRegressionTests.GatewayHost;

namespace KSeFGateway.Api.Tests.Endpoints;

/// <summary>Recorded requests and responses of the current routes: existing callers depend on every name in them.</summary>
public class RouteExamplesTests(RouteExamplesTests.Recording recording) : IClassFixture<RouteExamplesTests.Recording>
{
    private const string Number = "1111111111-20260101-ABCDEF-123456-7A";

    // Left out on purpose: API documentation, which changes together with the new routes.
    private static readonly string[] Documentation = ["GET /openapi/{documentName}.json", "GET /scalar/{documentName?}",
        "GET /scalar/favicon.svg", "GET /scalar/scalar.aspnetcore.js", "GET /scalar/scalar.js"];

    [Fact]
    public void Examples_MatchApprovedFile()
    {
        var actual = recording.Json;
        var path = Path.Combine(AppContext.BaseDirectory, "Endpoints", "route-examples.approved.json");
        var approved = File.Exists(path) ? File.ReadAllText(path).Replace("\r\n", "\n") : "";
        if (approved == actual) return;
        var output = Path.Combine(AppContext.BaseDirectory, "route-examples.actual.json");
        File.WriteAllText(output, actual);
        string[] before = approved.Split('\n'), after = actual.Split('\n');
        var line = before.Zip(after).TakeWhile(pair => pair.First == pair.Second).Count();
        var name = after.Take(line + 1).LastOrDefault(l => l.StartsWith("    \"name\"", StringComparison.Ordinal))?.Trim();
        Assert.Fail($"The contract of a current route changed. First difference at line {line + 1}, example {name}\n" +
            $"  approved: {before.ElementAtOrDefault(line)?.Trim()}\n  actual:   {after.ElementAtOrDefault(line)?.Trim()}\n" +
            $"Compare {output} with src/KSeFGateway.Api.Tests/Endpoints/route-examples.approved.json " +
            "and copy it over only if existing callers keep working.");
    }

    [Fact]
    public void EveryExposedRoute_HasSuccessfulExample() =>
        Assert.Equal(recording.AppRoutes.Except(Documentation).Order(), recording.Succeeded.Order());

    private sealed record Example(string Name, string Method, string Url, string? Body = null, string? Nip = null,
        string Key = "admin", bool SignedIn = false, Action<Mock<IKSeFClient>>? Setup = null);

    public sealed class Recording : IAsyncLifetime
    {
        private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
        private static readonly JsonSerializerOptions Names = new(Web) { Converters = { new JsonStringEnumConverter() } };

        public string Json { get; private set; } = "";
        public string[] AppRoutes { get; private set; } = [];
        public HashSet<string> Succeeded { get; } = [];

        public Task DisposeAsync() => Task.CompletedTask;

        public async Task InitializeAsync()
        {
            using (var host = new GatewayHost())
            {
                using var http = host.CreateClient();
                AppRoutes = host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
                    .Select(e => $"{e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Single() ?? "GET"} {e.RoutePattern.RawText}")
                    .Distinct().ToArray();
            }
            var examples = Examples().ToArray();
            var results = new JsonNode[examples.Length];
            // Starting a host blocks its thread: all at once they would stall the timers of tests running in parallel.
            await Parallel.ForEachAsync(Enumerable.Range(0, examples.Length),
                new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) },
                async (i, _) => results[i] = await Run(examples[i]));
            foreach (var (example, result) in examples.Zip(results))
                if ((int)result["response"]!["status"]! < 300)
                {
                    var route = example.Url.Split('?')[0].Replace(Number, "{ksefNumber}");
                    foreach (var name in PathNames) route = route.Replace("the-" + name, $"{{{name}}}");
                    Succeeded.Add($"{example.Method} {route}");
                }
            var layout = new JsonSerializerOptions { WriteIndented = true, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
            Json = new JsonArray(results).ToJsonString(layout) + "\n";
        }

        private static async Task<JsonNode> Run(Example example)
        {
            JsonArray pdfCalls = [], invoices = [];
            using var pdf = new PdfFake(pdfCalls);
            var factory = new Mock<IHttpClientFactory>();
            factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(pdf, disposeHandler: false));
            // /ksef/v2 calls KSeF itself, not through the SDK.
            JsonArray ksefCalls = [];
            using var ksef = new KsefFake(ksefCalls);
            factory.Setup(f => f.CreateClient(KsefV2Endpoints.ClientName)).Returns(() => new HttpClient(ksef, disposeHandler: false));
            using var host = new GatewayHost(sdk: MockBehavior.Default, configure: services =>
            {
                services.RemoveAll<IHttpClientFactory>();
                services.AddSingleton(factory.Object);
            });
            host.Sdk.DefaultValueProvider = new FilledResponses();
            example.Setup?.Invoke(host.Sdk);
            host.Crypto.Setup(x => x.GetEncryptionData()).Returns(new EncryptionData { CipherKey = new byte[32], CipherIv = new byte[16],
                EncryptionInfo = new() { EncryptedSymmetricKey = "key", InitializationVector = "iv", PublicKeyId = new string('A', 43) + "=" } });
            host.Crypto.Setup(x => x.EncryptBytesWithAES256(It.IsAny<byte[]>(), It.IsAny<byte[]>(), It.IsAny<byte[]>()))
                .Callback((byte[] xml, byte[] _, byte[] _) => invoices.Add(Text(Encoding.UTF8.GetString(xml))))
                .Returns(new byte[16]);
            host.Crypto.Setup(x => x.GetMetaData(It.IsAny<byte[]>())).Returns(new FileMetadata { HashSHA = "hash", FileSize = 16 });

            using var http = host.CreateClient();
            if (example.SignedIn)
                foreach (var nip in new[] { "1111111111", "2222222222" })
                    await host.Services.GetRequiredService<TokenPool>().GetAccessTokenAsync(nip);
            using var request = new HttpRequestMessage(new HttpMethod(example.Method), example.Url);
            var headers = new JsonObject { ["X-Api-Key"] = example.Key };
            if (example.Key != "none")
                request.Headers.Add("X-Api-Key", example.Key == "client" ? GatewayHost.ClientKey : "host-key");
            if (example.Nip != null)
                request.Headers.Add("X-KSeF-NIP", (string)(headers["X-KSeF-NIP"] = example.Nip)!);
            if (example.Body != null)
            {
                var type = example.Body.StartsWith('<') ? "application/xml" : "application/json";
                request.Content = new StringContent(example.Body, Encoding.UTF8, type);
                headers["Content-Type"] = type;
            }
            using var response = await http.SendAsync(request);

            var answer = new JsonObject { ["status"] = (int)response.StatusCode, ["Content-Type"] = response.Content.Headers.ContentType?.ToString() };
            if (response.Headers.RetryAfter is { } retry) answer["Retry-After"] = retry.ToString();
            if (response.Content.Headers.ContentDisposition is { } disposition) answer["Content-Disposition"] = disposition.ToString();
            var body = await response.Content.ReadAsStringAsync();
            answer["body"] = response.Content.Headers.ContentType?.MediaType == "application/json" ? JsonNode.Parse(body) : Text(body);
            if (answer["body"] is JsonObject envelope && envelope["correlationId"] != null) envelope["correlationId"] = "<correlationId>";

            var result = new JsonObject
            {
                ["name"] = example.Name, ["method"] = example.Method, ["url"] = example.Url, ["headers"] = headers,
                ["body"] = example.Body is null ? null : Text(example.Body),
                ["response"] = answer,
                ["sdkCalls"] = new JsonArray(host.Sdk.Invocations.Select(Call).ToArray())
            };
            if (invoices.Count > 0) result["encryptedInvoices"] = invoices;
            if (pdfCalls.Count > 0) result["pdfCalls"] = pdfCalls;
            if (ksefCalls.Count > 0) result["ksefCalls"] = ksefCalls;
            return result;
        }

        private static JsonNode Call(IInvocation invocation)
        {
            var call = new JsonObject { ["method"] = invocation.Method.Name };
            foreach (var (parameter, value) in invocation.Method.GetParameters().Zip(invocation.Arguments))
            {
                if (parameter.ParameterType == typeof(CancellationToken)) continue;
                // The token itself stays out; the context it belongs to is part of the behavior.
                if (parameter.Name == "accessToken") call["context"] = ((string)value!).Replace("access-", "");
                else call[parameter.Name!] = Stable(JsonSerializer.SerializeToNode(value, parameter.ParameterType, Names));
            }
            return call;
        }

        private static JsonNode? Stable(JsonNode? node)
        {
            if (node is JsonObject value)
                foreach (var (name, child) in value.ToArray())
                    value[name] = name == "encryptedInvoiceContent" ? "<encrypted>" : Stable(child?.DeepClone());
            else if (node is JsonArray array)
                for (var i = 0; i < array.Count; i++) array[i] = Stable(array[i]?.DeepClone());
            else if (node is JsonValue scalar && scalar.TryGetValue(out string? text) && text!.Contains('T')
                && DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out var time))
            {
                var age = DateTimeOffset.UtcNow - time;
                if (age.Duration() < TimeSpan.FromHours(1)) return "<now>";
                if ((age - TimeSpan.FromDays(30)).Duration() < TimeSpan.FromHours(1)) return "<now-30d>";
            }
            return node;
        }

        // Multiline text becomes an array of lines, so that a difference points at one of them.
        private static JsonNode Text(string text)
        {
            text = Regex.Replace(text, "(?<=<DataWytworzeniaFa>)[^<]+", "created");
            var lines = text.ReplaceLineEndings("\n").Split('\n');
            return lines.Length == 1 ? JsonValue.Create(text) : new JsonArray(lines.Select(l => (JsonNode)l).ToArray());
        }

        private static IEnumerable<Example> Examples()
        {
            Example Get(string name, string url) => new(name, "GET", url);
            Example Post(string name, string url, string body) => new(name, "POST", url, body);

            yield return Get("health", "/health") with { Key = "none" };
            yield return Get("status", "/ksef/status") with { SignedIn = true };
            yield return Get("status for a client key", "/ksef/status") with { Key = "client" };
            yield return Get("contexts", "/ksef/contexts") with { SignedIn = true };
            yield return Get("invoice XML", $"/ksef/invoice/{Number}") with { Nip = "2222222222" };
            yield return Get("invoice PDF", $"/ksef/invoice/{Number}/pdf");
            foreach (var role in new[] { "received", "issued" })
            {
                yield return Get($"{role}, default range", $"/ksef/invoices/{role}");
                yield return Get($"{role}, given range and page",
                    $"/ksef/invoices/{role}?from=2026-01-01T00:00:00Z&to=2026-02-01T00:00:00%2B01:00&page=2&pageSize=10");
            }
            yield return Get("new received, no checkpoint", "/ksef/invoices/received/new");
            // One page only: the next checkpoint is the one KSeF reports, not the latest invoice.
            yield return Get("new received since checkpoint", "/ksef/invoices/received/new?since=2026-01-01T00:00:00Z") with
            {
                Setup = sdk => sdk.Setup(x => x.QueryInvoiceMetadataAsync(It.IsAny<InvoiceQueryFilters>(), It.IsAny<string>(),
                    It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<SortOrder>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(new PagedInvoiceResponse { Invoices = [(InvoiceSummary)Fill(typeof(InvoiceSummary))],
                        PermanentStorageHwmDate = new DateTimeOffset(2001, 3, 4, 5, 6, 7, TimeSpan.Zero) })
            };

            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root != null && !Directory.Exists(Path.Combine(root.FullName, "examples"))) root = root.Parent;
            var folder = Directory.Exists("/docs/examples") ? "/docs/examples" : Path.Combine(root!.FullName, "examples");
            foreach (var file in Directory.GetFiles(folder, "invoice-*.json").Order(StringComparer.Ordinal))
                yield return Post($"friendly {Path.GetFileNameWithoutExtension(file)}", "/ksef/invoice",
                    JsonNode.Parse(File.ReadAllText(file))!.ToJsonString()) with { Nip = "1111111111", Setup = Accepted };
            // The request fields which the files in examples/ leave out.
            yield return Post("friendly, remaining fields", "/ksef/invoice", """
                {"invoiceNumber":"FV/1","issueDate":"2026-03-24","saleDate":"2026-03-24","type":"ROZ",
                 "seller":{"nip":"1111111111","name":"Seller","address":{"street":"Street 1","city":"City"}},
                 "buyer":{"taxId":"US-1","name":"Buyer","email":"buyer@example.com","phone":"987654321","address":{"street":"Street 2","city":"City","country":"US"}},
                 "items":[{"name":"Item","quantity":2,"unitPrice":100,"vatRate":"np I"}],
                 "payment":{"paid":false,"method":"other","methodDescription":"barter"},
                 "advanceInvoices":[{"outsideKsef":true,"invoiceNumber":"ZAL/1","amounts":[{"vatRate":"np I","net":50,"vat":0}]}]}
                """) with { Setup = Accepted };
            yield return Post("friendly, without identifier, corrected KSeF invoice", "/ksef/invoice", """
                {"invoiceNumber":"KOR/1","issueDate":"2026-03-24","saleDate":"2026-03-24","type":"KOR",
                 "seller":{"nip":"1111111111","name":"Seller","address":{"street":"Street 1","city":"City"}},
                 "buyer":{"noId":true,"name":"Buyer","address":{"street":"Street 2","city":"City"}},
                 "items":[{"name":"Item","quantity":-1,"unitPrice":10,"vatRate":23}],"correctionReason":"return",
                 "correctedInvoice":{"issueDate":"2026-03-01","invoiceNumber":"FV/0","ksefNumber":"KSEF-NUMBER"}}
                """.Replace("KSEF-NUMBER", Number)) with { Setup = Accepted };

            const string Xml = "<Faktura><Podmiot1><DaneIdentyfikacyjne><NIP>2222222222</NIP></DaneIdentyfikacyjne></Podmiot1></Faktura>";
            const string XmlJs = """{"Faktura":{"Podmiot1":{"DaneIdentyfikacyjne":{"NIP":{"_text":"2222222222"}}}}}""";
            yield return Post("send XML", "/ksef/send", Xml) with { Setup = Accepted };
            yield return Post("send xml-js JSON", "/ksef/send/json", XmlJs) with { Setup = Accepted };
            yield return Post("send rejected", "/ksef/send", Xml) with { Setup = sdk => Status(sdk, 450) };
            yield return Post("send duplicate", "/ksef/send", Xml) with { Setup = sdk => Status(sdk, 440,
                new() { ["originalKsefNumber"] = Number, ["originalSessionReferenceNumber"] = "original-session" }) };
            yield return Post("send with unknown result", "/ksef/send", Xml) with { Setup = sdk =>
            {
                Accepted(sdk);
                sdk.Setup(x => x.GetSessionInvoiceAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                    .ThrowsAsync(new KsefApiException("refused", HttpStatusCode.BadRequest, null!, null!));
            } };

            foreach (var endpoint in SdkEndpointPolicy.Select(SdkReflector.DiscoverEndpoints(), "safe")
                .OrderBy(e => e.Route, StringComparer.Ordinal))
            {
                string Request(JsonSerializerOptions options) => new JsonObject(endpoint.BusinessParameters.Select(p =>
                    KeyValuePair.Create(p.Name!, JsonSerializer.SerializeToNode(Fill(p.ParameterType), p.ParameterType, options)))).ToJsonString();
                var name = $"{endpoint.GroupName}/{endpoint.MethodName}";
                yield return Post(name, endpoint.Route, Request(Names));
                if (Request(Web) != Request(Names))
                    yield return Post(name + ", list values as numbers", endpoint.Route, Request(Web));
                if (endpoint.MethodName == "export-invoices")
                    yield return Post(name + ", unwrapped body", endpoint.Route, JsonSerializer.Serialize(
                        Fill(endpoint.BusinessParameters[0].ParameterType), endpoint.BusinessParameters[0].ParameterType, Names));
            }

            yield return Post("400 invalid JSON, friendly", "/ksef/invoice", "{");
            yield return Post("400 invalid JSON, SDK route", "/ksef/online-session/close-online-session", "{");
            yield return Post("400 field errors", "/ksef/invoice", """{"seller":{},"buyer":{},"items":[{"quantity":0,"unitPrice":-1,"vatRate":23}]}""");
            yield return Post("400 no fields", "/ksef/invoice", """{"type":"KOR","payment":{}}""");
            yield return Get("400 invalid KSeF number", "/ksef/invoice/not_a_number");
            yield return Get("401 without key", "/ksef/status") with { Key = "none" };
            yield return Get("403 client key, foreign NIP", $"/ksef/invoice/{Number}") with { Key = "client", Nip = "2222222222" };
            yield return Get("404 unknown NIP", $"/ksef/invoice/{Number}") with { Nip = "9999999999" };
            foreach (var (name, error) in new (string, Exception)[]
            {
                ("429 rate limit", new KsefRateLimitException("limited", 42, null, null!)),
                ("502 KSeF error", new KsefApiException("upstream failed", HttpStatusCode.InternalServerError, null!, null!)),
                ("503 circuit open", new KsefCircuitBreakerOpenException("circuit open", TimeSpan.FromSeconds(17))),
                ("504 KSeF timeout", new TimeoutException())
            })
                yield return Get(name, $"/ksef/invoice/{Number}") with { Setup = sdk => sdk
                    .Setup(x => x.GetInvoiceAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ThrowsAsync(error) };

            var sdk = SdkReflector.DiscoverEndpoints();
            foreach (var operation in KsefOperations.Select("safe").OrderBy(o => o.Path, StringComparer.Ordinal))
            {
                var url = "/ksef/v2" + operation.Path.Replace("{ksefNumber}", Number);
                foreach (var parameter in PathNames) url = url.Replace($"{{{parameter}}}", "the-" + parameter);
                var name = $"v2 {operation.Method} {operation.Path}";
                yield return operation.Method == "POST" ? Post(name, url, "{}") : Get(name, url);
            }
        }

        private static readonly string[] PathNames = ["referenceNumber", "invoiceReferenceNumber", "upoReferenceNumber"];

        private static void Accepted(Mock<IKSeFClient> sdk) => Status(sdk, 200);
        private static void Status(Mock<IKSeFClient> sdk, int code, Dictionary<string, string>? extensions = null) =>
            sdk.Setup(x => x.GetSessionInvoiceAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new SessionInvoice { KsefNumber = code == 200 ? Number : null!,
                    Status = new InvoiceStatusInfo { Code = code, Description = "description", Extensions = extensions! } });
    }

    /// <summary>A value with every field set, nested ones included, so that a field which disappears is visible.</summary>
    internal static object Fill(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type == typeof(string) || type == typeof(object)) return "text";
        if (type == typeof(Uri)) return new Uri("https://api-test.ksef.mf.gov.pl/file");
        if (type == typeof(DateTime)) return new DateTime(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        if (type == typeof(DateTimeOffset)) return new DateTimeOffset(2001, 2, 3, 4, 5, 6, TimeSpan.Zero);
        if (type.IsEnum) return Enum.GetValues(type).Cast<object>().Last();
        if (type == typeof(bool)) return true;
        if (type.IsPrimitive || type == typeof(decimal)) return Convert.ChangeType(1, type);
        if (typeof(Stream).IsAssignableFrom(type)) return null!;
        if (type == typeof(byte[])) return new byte[] { 1 };
        if (type.IsGenericType && typeof(IEnumerable).IsAssignableFrom(type))
        {
            var items = type.GetGenericArguments();
            if (items.Length == 2)
            {
                var map = (IDictionary)Activator.CreateInstance(typeof(Dictionary<,>).MakeGenericType(items))!;
                map.Add(Fill(items[0]), Fill(items[1]));
                return map;
            }
            var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(items))!;
            list.Add(Fill(items[0]));
            return list;
        }
        var value = RuntimeHelpers.GetUninitializedObject(type);
        for (var owner = type; owner != typeof(object) && owner != typeof(ValueType); owner = owner!.BaseType)
            foreach (var field in owner!.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                field.SetValue(value, Fill(field.FieldType));
        return value;
    }

    private sealed class FilledResponses : DefaultValueProvider
    {
        protected override object GetDefaultValue(Type type, Mock mock) => type == typeof(Task) ? Task.CompletedTask
            : typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(type.GenericTypeArguments)
                .Invoke(null, [Fill(type.GenericTypeArguments[0])])!;
    }

    private sealed class KsefFake(JsonArray calls) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            calls.Add(new JsonObject { ["method"] = request.Method.Method, ["url"] = request.RequestUri!.ToString(),
                ["context"] = request.Headers.Authorization?.Parameter?.Replace("access-", ""),
                ["body"] = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct) });
            return new(HttpStatusCode.OK) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
        }
    }

    private sealed class PdfFake(JsonArray calls) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            calls.Add(new JsonObject { ["url"] = request.RequestUri!.ToString(),
                ["Content-Type"] = request.Content!.Headers.ContentType!.ToString(), ["body"] = await request.Content.ReadAsStringAsync(ct) });
            var answer = request.RequestUri.AbsolutePath == "/json-to-xml" ? "<Faktura>converted</Faktura>" : "%PDF-fake";
            return new(HttpStatusCode.OK) { Content = new StringContent(answer) };
        }
    }
}
