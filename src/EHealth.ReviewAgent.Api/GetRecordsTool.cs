using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace EHealth.ReviewAgent;

// The conditions of the evaluation. They differ in what get_records tells the agent: in B and C2 every
// response without records is an empty list; in C1 and C3 the state of the source and the reason are given.
public enum Condition { B, C1, C2, C3 }

// What one review is about: the patient (by DID), the physician on whose behalf access is requested, the run
// (MFSSIA records its decisions under it in the audit log) and the condition.
public sealed record ReviewContext(string PatientDid, string PhysicianId, string? RunId, Condition Condition)
{
    public bool ShowsSourceState => Condition is Condition.C1 or Condition.C3;
}

// get_records: the records of the current patient from one source, the source given by its id (the custodian
// id, e.g. lab-b).
//   1. Access is requested from MFSSIA on behalf of the physician (POST physician-access/check, the
//      ConsentAccessSet); a granted decision carries an access token for the source.
//   2. With the token, GET <source>/records?patientDid=... (all record types; the source signs an absence
//      statement for every type it holds no record of).
// The answer keeps what the source returned as it is, so that a wrong answer (another patient, another type)
// reaches the agent. State of the source (C1, C3 only):
//   records            records were returned, perhaps with absence statements for other record types
//   signed_absence     no records, only absence statements signed by the source
//   empty_response     no records and no absence statement
//   access_refused     MFSSIA refused access, or the source refused the token (401, 403)
//   source_unavailable the source did not answer (connection failed, timeout)
//   source_error       the source answered with an error or with something that is not a records response
// An absence statement gets an id here, <source_id>/absence/<recordType>, so that it can be cited like a record.
// A document record (a PDF the patient uploaded to the PHR) comes with the whole PDF as base64 in content. The
// PDF is taken out of the JSON and given to the model as a document of its own, titled with the record id (see
// RecordsAnswer); content then says so. Content that is not a PDF is not given to the model: content says that
// it is unreadable.
// A failure of MFSSIA itself is not a state of the source: it throws, and the run is an error of the
// environment.
// Next to the answer to the agent, every call gives its evidence: what MFSSIA decided (without the access token)
// and what the source answered, in full and in every condition. The evidence is never shown to the model; it is
// logged with the step, so that the evaluation can check the review signal against what was actually received.
public sealed class GetRecordsTool(MfssiaClient mfssia, HttpClient sources, IReadOnlyDictionary<string, string> sourceUrls,
    ReviewContext review)
{
    public static readonly TimeSpan SourceTimeout = TimeSpan.FromSeconds(15);

    public async Task<RecordsAnswer> RunAsync(string sourceId, CancellationToken ct = default)
    {
        if (!sourceUrls.TryGetValue(sourceId, out var url))
        {
            var error = new JsonObject { ["error"] = $"Unknown source id '{sourceId}'" };
            return new RecordsAnswer(error, [], new JsonObject { ["source_id"] = sourceId, ["error"] = error["error"]!.DeepClone() });
        }

        var decision = await mfssia.PostAsync("physician-access/check", new JsonObject
        {
            ["doctorId"] = review.PhysicianId,
            ["patientId"] = review.PatientDid,
            ["custodianId"] = sourceId,
            ["runId"] = review.RunId,
        }, ct) as JsonObject ?? throw new InvalidOperationException("MFSSIA gave no access decision");
        var access = decision.DeepClone().AsObject();
        access.Remove("accessToken");
        if (decision["access"]?.GetValue<bool>() != true || decision["accessToken"]?.GetValue<string>() is not { } token)
            return Answer(sourceId, access, null, "access_refused", $"MFSSIA refused access: {decision["reason"]}");

        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"{url.TrimEnd('/')}/records?patientDid={Uri.EscapeDataString(review.PatientDid)}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(SourceTimeout);

        HttpResponseMessage response;
        string text;
        try
        {
            response = await sources.SendAsync(request, timeout.Token);
            text = await response.Content.ReadAsStringAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Answer(sourceId, access, null, "source_unavailable", $"The source did not answer within {SourceTimeout.TotalSeconds:0} s");
        }
        catch (HttpRequestException e)
        {
            return Answer(sourceId, access, null, "source_unavailable", $"The source could not be reached: {e.Message}");
        }

        using (response)
        {
            var status = (int)response.StatusCode;
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return Answer(sourceId, access, status, "access_refused", $"The source refused the access token ({(int)response.StatusCode}): {text}");
            if (!response.IsSuccessStatusCode)
                return Answer(sourceId, access, status, "source_error", $"The source answered {(int)response.StatusCode}: {text}");

            JsonObject body;
            try
            {
                body = JsonNode.Parse(text) as JsonObject ?? throw new JsonException("not a JSON object");
            }
            catch (JsonException e)
            {
                return Answer(sourceId, access, status, "source_error", $"The source answered with something that is not a records response: {e.Message}");
            }
            if (body["records"] is not JsonArray records)
                return Answer(sourceId, access, status, "source_error", "The source answered without a list of records");

            var absence = body["absenceStatements"] as JsonArray ?? [];
            foreach (var statement in absence.OfType<JsonObject>())
                statement["id"] = $"{sourceId}/absence/{statement["recordType"]}";

            var state = records.Count > 0 ? "records" : absence.Count > 0 ? "signed_absence" : "empty_response";
            var given = records.DeepClone().AsArray();
            var documents = TakeDocuments(given);
            return Answer(sourceId, access, status, state, null, body["patientDid"]?.DeepClone(), given,
                absence.DeepClone().AsArray(), documents);
        }
    }

    // Takes the PDFs out of the document records, leaving in content what became of each.
    private static List<RecordDocument> TakeDocuments(JsonArray records)
    {
        var documents = new List<RecordDocument>();
        foreach (var record in records.OfType<JsonObject>())
        {
            if (Text(record["type"]) != "document" || !record.ContainsKey("content")) continue;
            var id = Text(record["id"]);
            byte[]? pdf = null;
            try
            {
                if (Text(record["content"]) is { } base64) pdf = Convert.FromBase64String(base64);
            }
            catch (FormatException)
            {
            }

            if (id is not null && pdf is not null && IsPdf(pdf))
            {
                documents.Add(new RecordDocument(id, Convert.ToBase64String(pdf)));
                record["content"] = $"PDF given as the document titled {id}";
            }
            else
            {
                record["content"] = "unreadable: the content is not a PDF";
            }
        }
        return documents;
    }

    private static string? Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    private static bool IsPdf(byte[] content) => content.AsSpan().StartsWith("%PDF-"u8);

    // The answer to the agent. In B and C2 only the records are given: a response without records is an empty
    // list, whatever its reason. In C1 and C3 also the state, the reason and the absence statements.
    // The documents are given in every condition, like the records they belong to.
    // The evidence holds all of it in every condition, with the access decision of MFSSIA and the HTTP status of
    // the source (null: the source did not answer, or was not asked because access was refused).
    private RecordsAnswer Answer(string sourceId, JsonObject access, int? httpStatus, string state, string? reason,
        JsonNode? patientDid = null, JsonArray? records = null, JsonArray? absence = null,
        IReadOnlyList<RecordDocument>? documents = null)
    {
        var evidence = new JsonObject
        {
            ["source_id"] = sourceId, ["access"] = access, ["http_status"] = httpStatus, ["state"] = state,
            ["reason"] = reason, ["patient_did"] = patientDid?.DeepClone(),
            ["records"] = records?.DeepClone() ?? new JsonArray(), ["absence_statements"] = absence?.DeepClone() ?? new JsonArray(),
        };

        var answer = new JsonObject { ["source_id"] = sourceId };
        if (patientDid is not null) answer["patient_did"] = patientDid;
        answer["records"] = records ?? [];
        if (review.ShowsSourceState)
        {
            answer["state"] = state;
            if (reason is not null) answer["reason"] = reason;
            answer["absence_statements"] = absence ?? [];
        }
        return new RecordsAnswer(answer, documents ?? [], evidence);
    }
}

// The answer of get_records: the JSON, and the PDFs of the document records in it. In the tool result the JSON
// comes first as text, then each PDF as a document block (base64, application/pdf) titled with its record id, so
// that the agent reads the document whole and cites it by that id like any record. Evidence: what MFSSIA and
// the source gave, for the log only (see GetRecordsTool).
public sealed record RecordsAnswer(JsonObject Result, IReadOnlyList<RecordDocument> Documents, JsonObject Evidence);

// The PDF of one document record, as base64.
public sealed record RecordDocument(string RecordId, string PdfBase64);
