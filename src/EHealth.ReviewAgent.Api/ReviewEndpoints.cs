using System.Net;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;

namespace EHealth.ReviewAgent;

// The API of the agent for the organizations that use it, each calling with its own key (see ClientKeys).
public static class ReviewEndpoints
{
    // The condition of a review that names none: the agent is told the state of each source and its reason.
    public const Condition DefaultCondition = Condition.C3;

    public static void Map(WebApplication app)
    {
        var group = app.MapGroup("/api").WithTags("Review agent")
            .AddEndpointFilter(async (context, next) =>
                context.HttpContext.RequestServices.GetRequiredService<ClientKeys>().OrganizationOf(context.HttpContext.Request) is null
                    ? Results.Unauthorized()
                    : await next(context));

        // The profiles a review can run on (without keys), the default one, and the sources the agent may ask.
        group.MapGet("/agent", (IOptions<AgentOptions> options) =>
        {
            var o = options.Value;
            return Results.Ok(new
            {
                defaultProfile = o.DefaultProfile,
                profiles = o.Profiles.ToDictionary(p => p.Key, p => new
                {
                    provider = p.Value.Provider,
                    model = ChatClientFactory.ModelOf(p.Value),
                    maxSteps = p.Value.MaxSteps,
                    maxOutputTokens = p.Value.MaxOutputTokens,
                }),
                defaultCondition = DefaultCondition.ToString(),
                sources = o.Sources.Keys,
            });
        });

        // Review one prescription before it is issued, on behalf of the physician who prescribes it. The physician
        // must belong to the calling organization (MFSSIA physician registry): an organization has prescriptions
        // reviewed only for its own physicians. Profile: the default one when not given. Condition: a factor of the
        // evaluation (see Condition); a hospital gives none and gets the default.
        group.MapPost("/reviews", async (ReviewRequest req, HttpRequest http, ClientKeys clients,
            IOptions<AgentOptions> options, IHttpClientFactory factory, CancellationToken ct) =>
        {
            var o = options.Value;
            var organization = clients.OrganizationOf(http)!;
            if (string.IsNullOrWhiteSpace(req.DoctorId))
                return Results.BadRequest(new { error = "DoctorId is required" });
            if (!PatientDid.IsValid(req.PatientId))
                return Results.BadRequest(new { error = $"PatientId must be a DID {PatientDid.Prefix}<uuid>" });
            if (string.IsNullOrWhiteSpace(req.Medication) || string.IsNullOrWhiteSpace(req.Dosage))
                return Results.BadRequest(new { error = "Medication and Dosage are required" });
            var profileName = string.IsNullOrEmpty(req.Profile) ? o.DefaultProfile : req.Profile;
            if (!o.Profiles.TryGetValue(profileName, out var profile))
                return Results.BadRequest(new { error = $"Unknown profile '{profileName}'; profiles: {string.Join(", ", o.Profiles.Keys)}" });
            var condition = DefaultCondition;
            if (!string.IsNullOrEmpty(req.Condition) && !Enum.TryParse(req.Condition, true, out condition))
                return Results.BadRequest(new { error = $"Unknown condition '{req.Condition}'; conditions: {string.Join(", ", Enum.GetNames<Condition>())}" });

            var mfssia = new MfssiaClient(factory.CreateClient("mfssia"));
            if (await OrganizationOfPhysician(mfssia, req.DoctorId, ct) != organization)
                return Results.Json(new { error = $"Physician {req.DoctorId} is not a physician of {organization}" }, statusCode: 403);

            IChatClient chat;
            try
            {
                chat = ChatClientFactory.Create(profile, o.ApiKeys);
            }
            catch (InvalidOperationException e)
            {
                return Results.Json(new { error = e.Message }, statusCode: 503);
            }

            using (chat)
            {
                var agent = new ReviewAgent(chat, profile, o.Sources, mfssia, factory.CreateClient("sources"));
                var result = await agent.ReviewAsync(req.DoctorId, req.PatientId, req.Medication, req.Dosage, condition, req.RunId, ct);
                return Results.Ok(new
                {
                    organization,
                    profile = profileName,
                    provider = profile.Provider,
                    model = ChatClientFactory.ModelOf(profile),
                    condition = condition.ToString(),
                    result.Finished,
                    result.Answer,
                    result.FinishReason,
                    result.Steps,
                });
            }
        });
    }

    // The physician's organization in the MFSSIA physician registry, or null when the registry does not know them.
    private static async Task<string?> OrganizationOfPhysician(MfssiaClient mfssia, string doctorId, CancellationToken ct)
    {
        try
        {
            return (await mfssia.GetAsync($"physician-registry/{Uri.EscapeDataString(doctorId)}", ct))?["organizationId"]?.GetValue<string>();
        }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    // RunId: MFSSIA records its access decisions under it in the audit log (the evaluation's runs).
    private record ReviewRequest(string DoctorId, string PatientId, string Medication, string Dosage,
        string? Profile, string? Condition, string? RunId);
}
