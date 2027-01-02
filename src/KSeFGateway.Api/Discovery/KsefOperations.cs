using System.Text.Json;

namespace KSeFGateway.Api.Discovery;

/// <param name="Group">The SDK group which KSEF_SDK_ENDPOINTS has to allow; null when the SDK has none.</param>
/// <param name="IsRead">A read may be repeated; anything not recognised as one is treated as a write.</param>
public sealed record KsefOperation(string Method, string Path, string? Group, bool NeedsToken, bool IsRead, IReadOnlySet<string> Query);

/// <summary>Operations of the official KSeF API, taken from the pinned contract of the Ministry.</summary>
public static class KsefOperations
{
    // Contract tag to SDK group. Tags without an SDK counterpart are exposed by "all" only.
    private static readonly Dictionary<string, string> Groups = new(StringComparer.Ordinal)
    {
        ["Aktywne sesje"] = "active-sessions",
        ["Certyfikaty"] = "certificate",
        ["Identyfikatory wewnętrzne"] = "internal-ids",
        ["Identyfikatory zbiorcze"] = "collective-identifiers",
        ["Nadawanie uprawnień"] = "grant-permission",
        ["Odbieranie uprawnień"] = "revoke-permission",
        ["Operacje"] = "permission-operation",
        ["Pobieranie faktur"] = "invoice-download",
        ["Status wysyłki i UPO"] = "session-status",
        ["Tokeny KSeF"] = "ksef-token",
        ["Usługi Peppol"] = "peppol",
        ["Wyszukiwanie nadanych uprawnień"] = "search-permission",
        ["Wysyłka interaktywna"] = "online-session",
        ["Wysyłka wsadowa"] = "batch-session"
    };

    // Sending and exporting encrypt with the public key, so each of these groups brings it along.
    private const string PublicKeys = "/security/public-key-certificates";
    private static readonly string[] EncryptingGroups = ["online-session", "batch-session", "invoice-download"];

    private static bool IsRead(string method, string path) => method == "GET" || method == "POST"
        && (path.Split('/').Contains("query") || path is "/certificates/retrieve" or "/collective-identifiers/invoices");

    public static IReadOnlyList<KsefOperation> Select(string? selection)
    {
        using var stream = typeof(KsefOperations).Assembly.GetManifestResourceStream("ksef-openapi.json")!;
        using var contract = JsonDocument.Parse(stream);

        return (from path in contract.RootElement.GetProperty("paths").EnumerateObject()
                from operation in path.Value.EnumerateObject()
                let method = operation.Name.ToUpperInvariant()
                let tag = operation.Value.GetProperty("tags")[0].GetString()!
                // Left out: signing in is the gateway's own job, /testdata manages data of the TEST environment.
                where tag != "Uzyskiwanie dostępu" && !path.Name.StartsWith("/testdata/", StringComparison.Ordinal)
                let groupName = path.Name == PublicKeys
                    ? EncryptingGroups.FirstOrDefault(name => SdkEndpointPolicy.SelectsGroup(selection, name))
                    : Groups.GetValueOrDefault(tag)
                where selection?.Trim() == "all" || groupName != null && SdkEndpointPolicy.SelectsGroup(selection, groupName)
                select new KsefOperation(method, path.Name, groupName,
                    operation.Value.TryGetProperty("security", out _),
                    IsRead(method, path.Name), QueryNames(operation.Value))).ToArray();
    }

    private static IReadOnlySet<string> QueryNames(JsonElement operation) =>
        !operation.TryGetProperty("parameters", out var parameters) ? new HashSet<string>()
            : parameters.EnumerateArray().Where(p => p.GetProperty("in").GetString() == "query")
                .Select(p => p.GetProperty("name").GetString()!).ToHashSet(StringComparer.Ordinal);
}
