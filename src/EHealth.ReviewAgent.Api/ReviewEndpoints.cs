using System.Net;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;

namespace EHealth.ReviewAgent;

// The API of the agent for the organizations that use it, each calling with its own key (see ClientKeys).
public static class ReviewEndpoints
{
    public static void Map(WebApplication app)
    {
        var group = app.MapGroup("/api").WithTags("Review agent")
            .AddEndpointFilter(async (context, next) =>
                context.HttpContext.RequestServices.GetRequiredService<ClientKeys>().OrganizationOf(context.HttpContext.Request) is null
                    ? Results.Unauthorized()
                    : await next(context));

        // The provider, model and condition the reviews run on, and the sources the agent may ask.
        group.MapGet("/agent", (IOptions<AgentOptions> options) =>
        {
            var o = options.Value;
            return Results.Ok(new { provider = o.Provider, model = ChatClientFactory.ModelOf(o), condition = o.Condition.ToString(), sources = o.Sources.Keys });
        });

        // Review one prescription before it is issued, on behalf of the physician who prescribes it. The physician
        // must belong to the calling organization (MFSSIA physician registry): an organization has prescriptions
        // reviewed only for its own physicians.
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

            var mfssia = new MfssiaClient(factory.CreateClient("mfssia"));
            if (await OrganizationOfPhysician(mfssia, req.DoctorId, ct) != organization)
                return Results.Json(new { error = $"Physician {req.DoctorId} is not a physician of {organization}" }, statusCode: 403);

            IChatClient chat;
            try
            {
                chat = ChatClientFactory.Create(o);
            }
            catch (InvalidOperationException e)
            {
                return Results.Json(new { error = e.Message }, statusCode: 503);
            }

            using (chat)
            {
                var agent = new ReviewAgent(chat, o, mfssia, factory.CreateClient("sources"));
                var result = await agent.ReviewAsync(req.DoctorId, req.PatientId, req.Medication, req.Dosage, req.RunId, ct);
                return Results.Ok(new
                {
                    organization,
                    provider = o.Provider,
                    model = ChatClientFactory.ModelOf(o),
                    condition = o.Condition.ToString(),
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
    private record ReviewRequest(string DoctorId, string PatientId, string Medication, string Dosage, string? RunId);
}
