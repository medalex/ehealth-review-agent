using System.Diagnostics;
using System.Text.Json.Nodes;

namespace EHealth.ReviewAgent;

// The events of one review as they happen: model calls, tool calls and their results, and every HTTP request of the
// agent. Each event goes to the caller at once, as one JSON object per line (NDJSON), and to the service log. The
// service log gets at Information only the summary (tools, states, counts, times), never patient data; the whole
// event, records and model text included, only at Debug. Every event has type, t (seconds since the start) and
// summary.
public sealed class ReviewLog(HttpResponse response, ILogger logger, string reviewId)
{
    // The review the current request runs, for the HTTP handler (ReviewHttpLog), which has no other way to know it.
    private static readonly AsyncLocal<ReviewLog?> current = new();
    public static ReviewLog? Current { get => current.Value; set => current.Value = value; }

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    public string ReviewId => reviewId;
    public double Seconds => Math.Round(_clock.Elapsed.TotalSeconds, 1);

    public async Task WriteAsync(string type, string summary, JsonObject? data = null, CancellationToken ct = default)
    {
        var ev = new JsonObject { ["type"] = type, ["t"] = Seconds, ["summary"] = summary };
        foreach (var (key, value) in data ?? []) ev[key] = value?.DeepClone();
        logger.LogInformation("review {ReviewId} {Summary}", reviewId, summary);
        if (logger.IsEnabled(LogLevel.Debug)) logger.LogDebug("review {ReviewId} {Event}", reviewId, ev.ToJsonString());

        await _gate.WaitAsync(ct);
        try
        {
            await response.WriteAsync(ev.ToJsonString() + "\n", ct);
            await response.Body.FlushAsync(ct);
        }
        finally
        {
            _gate.Release();
        }
    }
}

// Reports every request of the agent to MFSSIA and to the sources into the log of the review it belongs to.
public sealed class ReviewHttpLog : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var log = ReviewLog.Current;
        if (log is null) return await base.SendAsync(request, ct);

        var method = request.Method.Method;
        var url = request.RequestUri?.ToString() ?? "";
        // The summary goes to the service log: the path only, the query may name the patient.
        var path = request.RequestUri is { } uri ? uri.GetLeftPart(UriPartial.Path) : url;
        var clock = Stopwatch.StartNew();
        try
        {
            var response = await base.SendAsync(request, ct);
            var ms = clock.ElapsedMilliseconds;
            await log.WriteAsync("http", $"{method} {path} → {(int)response.StatusCode} ({ms} ms)", new JsonObject
            {
                ["method"] = method, ["url"] = url, ["status"] = (int)response.StatusCode, ["ms"] = ms,
            }, ct);
            return response;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            var ms = clock.ElapsedMilliseconds;
            await log.WriteAsync("http", $"{method} {path} → failed: {e.Message} ({ms} ms)", new JsonObject
            {
                ["method"] = method, ["url"] = url, ["error"] = e.Message, ["ms"] = ms,
            }, CancellationToken.None);
            throw;
        }
    }
}
