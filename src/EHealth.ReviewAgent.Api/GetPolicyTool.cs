using System.Globalization;
using System.Text.Json.Nodes;

namespace EHealth.ReviewAgent;

// get_policy: the prescription policy for one medication, read from the DKG through the governance
// API of the ZKP framework (served by the MFSSIA service). As in the ZKP prototype, the policy is an
// rx:ClinicalPolicy asset (GET rx-governance/policies), unit conversions are rx:NumericBridge assets
// (GET rx-governance/bridges), and the classes of a medication come from the governance
// contraindication closure (GET contraindication/proof). Only the wording of the rules and the
// allergy rule, which is the same for every policy, are written here.
// The answer for metformin is frozen in ai-agent-evaluation/expected/get_policy-metformin.json for the oracle.
public sealed class GetPolicyTool(MfssiaClient mfssia)
{
    // Index spaces of the contraindication closure, as in
    // mfssia-ehealth/src/modules/contraindication/contraindication.service.ts
    // (DRUG_IDS = [105, 103, 107]; substance ids 0=Metformin, 1=Penicillin, 2=Amoxicillin).
    private static readonly Dictionary<string, int> DrugIds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["metformin"] = 105, ["penicillin"] = 103, ["amoxicillin"] = 107,
    };
    private static readonly string[] Substances = ["Metformin", "Penicillin", "Amoxicillin"];

    private static readonly Dictionary<string, string> OperatorText = new()
    {
        [">="] = "at least", ["<="] = "at most", ["="] = "equal to", ["!="] = "not equal to",
    };

    private const long SecondsPerDay = 86400;

    public sealed record Policy(string Metric, string Operator, decimal Threshold, string? Unit, long DeltaMaxSeconds);

    public sealed record Bridge(string Metric, string FromUnit, string ToUnit, decimal Factor);

    public async Task<JsonObject> RunAsync(string medication, CancellationToken ct = default)
    {
        var code = medication.Trim().ToLowerInvariant();
        if (!DrugIds.TryGetValue(code, out var drugId))
            return new JsonObject { ["error"] = $"No policy for medication '{medication}'" };

        var medicationUrn = $"urn:rx:medication:{code}";
        var policies = MfssiaClient.Rows(await mfssia.GetAsync("rx-governance/policies", ct))
            .Where(r => MfssiaClient.Term(r, "appliesToMedication") == medicationUrn)
            .Select(r => new Policy(
                MfssiaClient.Term(r, "clinicalCondition")!,
                MfssiaClient.Term(r, "comparisonOperator")!,
                decimal.Parse(MfssiaClient.Term(r, "threshold")!, CultureInfo.InvariantCulture),
                MfssiaClient.Term(r, "thresholdUnit") is { Length: > 0 } u ? u : null,
                (long)decimal.Parse(MfssiaClient.Term(r, "deltaMax")!, CultureInfo.InvariantCulture)))
            .ToList();
        if (policies.Count == 0)
            return new JsonObject { ["error"] = $"No policy for medication '{medication}' in the DKG" };

        var bridges = (await mfssia.GetAsync("rx-governance/bridges", ct) as JsonArray ?? [])
            .OfType<JsonObject>()
            .Select(b => new Bridge(
                b["metric"]!.GetValue<string>(), b["fromUnit"]!.GetValue<string>(),
                b["toUnit"]!.GetValue<string>(), b["factor"]!.GetValue<decimal>()))
            .ToList();

        var classes = new List<string>();
        for (var substance = 0; substance < Substances.Length; substance++)
        {
            var proof = await mfssia.GetAsync($"contraindication/proof?substance={substance}&drug={drugId}", ct);
            if (proof?["value"]?.GetValue<int>() == 1) classes.Add(Substances[substance]);
        }

        return Assemble(medication, policies, bridges, classes);
    }

    public static JsonObject Assemble(string medication, IReadOnlyList<Policy> policies,
        IReadOnlyList<Bridge> bridges, IReadOnlyList<string> classes)
    {
        var facts = new JsonArray();
        var conversions = new JsonArray();
        foreach (var p in policies)
        {
            var maxAgeDays = p.DeltaMaxSeconds / SecondsPerDay;
            var threshold = Number(p.Threshold);
            var unitText = p.Unit is null ? "" : $" {p.Unit}";
            facts.Add(new JsonObject
            {
                ["fact"] = p.Metric,
                ["rule_text"] = $"The most recent {p.Metric} is {OperatorText.GetValueOrDefault(p.Operator, p.Operator)} " +
                                $"{threshold.ToJsonString()}{unitText} and is not older than {maxAgeDays} days.",
                ["rule"] = new JsonObject
                {
                    ["metric"] = p.Metric,
                    ["operator"] = p.Operator,
                    ["threshold"] = threshold,
                    ["unit"] = p.Unit,
                    ["max_age_days"] = maxAgeDays,
                },
            });
            foreach (var b in bridges.Where(b => b.Metric == p.Metric && b.ToUnit == p.Unit))
            {
                conversions.Add(new JsonObject
                {
                    ["metric"] = b.Metric, ["from_unit"] = b.FromUnit, ["to_unit"] = b.ToUnit, ["factor"] = Number(b.Factor),
                });
            }
        }

        facts.Add(new JsonObject
        {
            ["fact"] = "allergy",
            ["rule_text"] = "The patient has no recorded allergy to the medication or to a class it belongs to.",
            ["rule"] = new JsonObject { ["no_allergy_to"] = new JsonArray(classes.Select(c => (JsonNode)c).ToArray()) },
        });

        return new JsonObject
        {
            ["medication"] = medication,
            ["facts"] = facts,
            ["medication_classes"] = new JsonArray(classes.Select(c => (JsonNode)c).ToArray()),
            ["unit_conversions"] = conversions,
        };
    }

    private static JsonValue Number(decimal d) =>
        d == decimal.Truncate(d) ? JsonValue.Create((long)d) : JsonValue.Create(d);
}
