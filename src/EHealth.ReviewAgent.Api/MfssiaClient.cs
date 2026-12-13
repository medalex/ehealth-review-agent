using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace EHealth.ReviewAgent;

// HTTP client of the MFSSIA service (access decisions and the governance API of the ZKP framework,
// which runs in the same service). MFSSIA wraps every answer as
// {"success", "message", "data", "statusCode", "timestamp"}; the methods return "data".
public sealed class MfssiaClient
{
    public const string DefaultBaseUrl = "http://localhost:4000/api";

    private readonly HttpClient _http;

    public MfssiaClient(HttpClient http) => _http = http;

    public static MfssiaClient Create(string? baseUrl = null) => new(new HttpClient
    {
        BaseAddress = new Uri((baseUrl ?? Environment.GetEnvironmentVariable("MFSSIA_URL") ?? DefaultBaseUrl)
            .TrimEnd('/') + "/"),
        Timeout = TimeSpan.FromSeconds(120),
    });

    public async Task<JsonNode?> GetAsync(string path, CancellationToken ct = default) =>
        Unwrap(await _http.GetFromJsonAsync<JsonNode>(path.TrimStart('/'), ct));

    public async Task<JsonNode?> PostAsync(string path, JsonNode body, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsJsonAsync(path.TrimStart('/'), body, ct);
        resp.EnsureSuccessStatusCode();
        return Unwrap(await resp.Content.ReadFromJsonAsync<JsonNode>(ct));
    }

    public static JsonNode? Unwrap(JsonNode? body) =>
        body is JsonObject o && o.ContainsKey("success") && o.ContainsKey("data") ? o["data"] : body;

    // Rows of a SPARQL query answered through MFSSIA: {"data": [...]} or [...].
    public static IEnumerable<JsonObject> Rows(JsonNode? result) =>
        (result is JsonObject o ? o["data"] : result) is JsonArray a ? a.OfType<JsonObject>() : [];

    // An RDF term of a SPARQL row, such as "30"^^xsd:decimal or <urn:...>, as its bare value.
    public static string? Term(JsonObject row, string name)
    {
        var node = row[name] ?? row["?" + name];
        var s = node switch
        {
            JsonValue v when v.TryGetValue<string>(out var str) => str,
            JsonObject o => o["value"]?.ToString(),
            null => null,
            _ => node.ToString(),
        };
        if (s is null) return null;
        var i = s.IndexOf("^^", StringComparison.Ordinal);
        if (i >= 0) s = s[..i];
        if (s.StartsWith('<') && s.EndsWith('>')) s = s[1..^1];
        return s.Trim('"');
    }
}
