using System.Security.Cryptography;
using System.Text;

namespace EHealth.ReviewAgent;

// The organizations that use the agent, each with its own key (section "Clients": Clients__<organization id>=<key>,
// e.g. Clients__hospital-1). A request carries the key as a bearer token; the organization is the one the key
// belongs to, never one the request names. No key configured: every request is refused.
public sealed class ClientKeys(IReadOnlyDictionary<string, string> keys)
{
    public const string Section = "Clients";

    public static ClientKeys FromConfig(IConfiguration config) =>
        new(config.GetSection(Section).GetChildren()
            .Where(c => !string.IsNullOrEmpty(c.Value))
            .ToDictionary(c => c.Key, c => c.Value!));

    // The organization of the key in the Authorization header, or null.
    public string? OrganizationOf(HttpRequest request)
    {
        var header = request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.Ordinal)) return null;
        var given = Encoding.UTF8.GetBytes(header["Bearer ".Length..].Trim());
        string? found = null;
        foreach (var (organization, key) in keys)
            if (CryptographicOperations.FixedTimeEquals(given, Encoding.UTF8.GetBytes(key)))
                found = organization;
        return found;
    }
}
