namespace EHealth.ReviewAgent;

// The one identifier of a patient, everywhere: in this database, in the APIs and the portals, in MFSSIA and the
// DKG, in the access tokens and in the ZKP. A DID, did:mfssia:patient:<uuid>, with the uuid in lower case so that
// two spellings of one patient cannot arise.
public static class PatientDid
{
    public const string Prefix = "did:mfssia:patient:";

    public static string New() => Prefix + Guid.NewGuid();

    public static bool IsValid(string? value) =>
        value is not null
        && value.StartsWith(Prefix, StringComparison.Ordinal)
        && Guid.TryParseExact(value.AsSpan(Prefix.Length), "D", out var id)
        && value.AsSpan(Prefix.Length).SequenceEqual(id.ToString());
}
