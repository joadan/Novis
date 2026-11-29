using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

using Novis.Http;

namespace Novis.Client;

/// <summary>
/// <see cref="INovisClient"/> over an <see cref="HttpClient"/> whose
/// <see cref="HttpClient.BaseAddress"/> is the API's root, for example
/// <c>https://jobs.example.com/novis/api/</c>. Register it with <c>AddNovisClient</c>, which also lets
/// you add authentication handlers, or construct it over your own <see cref="HttpClient"/>.
/// </summary>
public sealed class NovisClient : INovisClient
{
    private static readonly TimeSpan MaxReconnectDelay = TimeSpan.FromSeconds(30);

    private readonly HttpClient _http;
    private readonly Uri _root;

    /// <summary>Creates a client over <paramref name="http"/>.</summary>
    /// <param name="http">The HTTP client. Its <see cref="HttpClient.BaseAddress"/> must be set to the API's root.</param>
    /// <exception cref="ArgumentException"><paramref name="http"/> has no base address.</exception>
    public NovisClient(HttpClient http)
    {
        ArgumentNullException.ThrowIfNull(http);
        Uri root = http.BaseAddress ?? throw new ArgumentException("The HttpClient needs a BaseAddress: the Novis API's root, for example https://jobs.example.com/novis/api/.", nameof(http));
        _http = http;

        // "…/novis/api" and "…/novis/api/" mean the same; relative paths resolve under it either way.
        _root = root.AbsoluteUri.EndsWith('/') ? root : new Uri(root.AbsoluteUri + "/");
    }

    private static NovisJsonContext Json => NovisJsonContext.Default;

    /// <inheritdoc />
    public Task<IReadOnlyList<JobSummary>> GetJobsAsync(CancellationToken cancellationToken = default) =>
        GetAsync("jobs", Json.IReadOnlyListJobSummary, cancellationToken);

    /// <inheritdoc />
    public async Task<JobSummary?> GetJobAsync(string jobName, CancellationToken cancellationToken = default)
    {
        using HttpResponseMessage response = await _http.GetAsync(Url(Job(jobName)), cancellationToken).ConfigureAwait(false);
        return response.StatusCode == HttpStatusCode.NotFound ? null : await ReadAsync(response, Json.JobSummary, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<JobRun>> GetActiveRunsAsync(string? jobName = null, CancellationToken cancellationToken = default) =>
        GetAsync(new Query("runs").Add("job", jobName).ToString(), Json.IReadOnlyListJobRun, cancellationToken);

    /// <inheritdoc />
    public Task<JobHistoryPage> GetHistoryAsync(JobHistoryQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        string path = new Query("history")
            .Add("job", query.JobName)
            .Add("outcome", query.Outcome?.ToString())
            .Add("from", query.From?.ToString("O", CultureInfo.InvariantCulture))
            .Add("to", query.To?.ToString("O", CultureInfo.InvariantCulture))
            .Add("pageSize", query.PageSize.ToString(CultureInfo.InvariantCulture))
            .Add("continuationToken", query.ContinuationToken)
            .ToString();
        return GetAsync(path, Json.JobHistoryPage, cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<JobServer>> GetServersAsync(CancellationToken cancellationToken = default) =>
        GetAsync("servers", Json.IReadOnlyListJobServer, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<JobRunOutput>> GetOutputAsync(Guid runId, long afterSequence = 0, int limit = 500, CancellationToken cancellationToken = default) =>
        GetAsync(
            new Query($"runs/{runId:D}/output")
                .Add("after", afterSequence.ToString(CultureInfo.InvariantCulture))
                .Add("limit", limit.ToString(CultureInfo.InvariantCulture))
                .ToString(),
            Json.IReadOnlyListJobRunOutput,
            cancellationToken);

    /// <inheritdoc />
    public Task<SchedulePreview> PreviewScheduleAsync(string cron, string? timeZoneId = null, int count = 5, CancellationToken cancellationToken = default) =>
        GetAsync(
            new Query("schedules/preview")
                .Add("cron", cron)
                .Add("timeZone", timeZoneId)
                .Add("count", count.ToString(CultureInfo.InvariantCulture))
                .ToString(),
            Json.SchedulePreview,
            cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<string>> GetTimeZoneIdsAsync(CancellationToken cancellationToken = default) =>
        GetAsync("timezones", Json.IReadOnlyListString, cancellationToken);

    /// <inheritdoc />
    public async Task<TriggerResult> TriggerAsync(string jobName, CancellationToken cancellationToken = default)
    {
        using HttpResponseMessage response = await _http.PostAsync(Url(Job(jobName) + "/trigger"), content: null, cancellationToken).ConfigureAwait(false);
        return response.StatusCode == HttpStatusCode.NotFound
            ? new TriggerResult(EnqueueResult.JobNotFound, null)
            : await ReadAsync(response, Json.TriggerResult, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<bool> PauseAsync(string jobName, CancellationToken cancellationToken = default) =>
        CommandAsync(HttpMethod.Post, Job(jobName) + "/pause", cancellationToken);

    /// <inheritdoc />
    public Task<bool> ResumeAsync(string jobName, CancellationToken cancellationToken = default) =>
        CommandAsync(HttpMethod.Post, Job(jobName) + "/resume", cancellationToken);

    /// <inheritdoc />
    public async Task<ScheduleChangeResult> SetScheduleAsync(string jobName, string? cron, string? timeZoneId, CancellationToken cancellationToken = default)
    {
        using JsonContent body = JsonContent.Create(new ScheduleChangeRequest(cron, timeZoneId), Json.ScheduleChangeRequest);
        using HttpResponseMessage response = await _http.PutAsync(Url(Job(jobName) + "/schedule"), body, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return new ScheduleChangeResult(ScheduleStatus.JobNotFound, await ProblemDetailAsync(response, cancellationToken).ConfigureAwait(false));
        }

        // An invalid cron or time zone is 400 with the result as the body; anything else 400 is a real error.
        return response.StatusCode == HttpStatusCode.BadRequest && response.Content.Headers.ContentType?.MediaType == "application/json"
            ? await response.Content.ReadFromJsonAsync(Json.ScheduleChangeResult, cancellationToken).ConfigureAwait(false)
                ?? throw new HttpRequestException("The server sent an empty response.", null, response.StatusCode)
            : await ReadAsync(response, Json.ScheduleChangeResult, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<ScheduleChangeResult> ResetScheduleAsync(string jobName, CancellationToken cancellationToken = default) =>
        await CommandAsync(HttpMethod.Delete, Job(jobName) + "/schedule", cancellationToken).ConfigureAwait(false)
            ? new ScheduleChangeResult(ScheduleStatus.Ok)
            : new ScheduleChangeResult(ScheduleStatus.JobNotFound, $"There's no job named '{jobName}'.");

    /// <inheritdoc />
    public Task<bool> CancelRunAsync(Guid runId, CancellationToken cancellationToken = default) =>
        CommandAsync(HttpMethod.Post, $"runs/{runId:D}/cancel", cancellationToken);

    /// <inheritdoc />
    public Task<bool> RemoveJobAsync(string jobName, CancellationToken cancellationToken = default) =>
        CommandAsync(HttpMethod.Delete, Job(jobName), cancellationToken);

    /// <inheritdoc />
    /// <remarks>
    /// The first connection's failure is thrown, so a wrong address or missing access shows at once.
    /// After that, a dropped or ended stream is reopened with <c>Last-Event-ID</c>, waiting 1 s, then
    /// longer up to 30 s while the server stays away (unreachable or answering 5xx). A refusal, such as
    /// 401 after a token expired, is thrown.
    /// </remarks>
    public async IAsyncEnumerable<JobEvent> SubscribeAsync(long? afterPosition = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        long? last = afterPosition;
        bool connected = false;
        TimeSpan delay = TimeSpan.FromSeconds(1);

        while (!cancellationToken.IsCancellationRequested)
        {
            HttpResponseMessage? response = null;
            try
            {
                response = await OpenEventsAsync(last, cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException ex) when (connected && !cancellationToken.IsCancellationRequested && ex.StatusCode is null or >= HttpStatusCode.InternalServerError)
            {
                // The server is away (restarting, say): try again below. A refusal (401, 403) is thrown.
            }

            if (response is not null)
            {
                using (response)
                {
                    connected = true;
                    delay = TimeSpan.FromSeconds(1);
                    Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                    await using (stream.ConfigureAwait(false))
                    {
                        IAsyncEnumerator<SseItem<string>> items = SseParser.Create(stream).EnumerateAsync(cancellationToken).GetAsyncEnumerator(cancellationToken);
                        try
                        {
                            while (await NextAsync(items, cancellationToken).ConfigureAwait(false))
                            {
                                JobEvent? jobEvent = JsonSerializer.Deserialize(items.Current.Data, Json.JobEvent);
                                if (jobEvent is not null)
                                {
                                    last = jobEvent.Position;
                                    yield return jobEvent;
                                }
                            }
                        }
                        finally
                        {
                            await items.DisposeAsync().ConfigureAwait(false);
                        }
                    }
                }
            }

            if (cancellationToken.IsCancellationRequested)
            {
                yield break;
            }

            try
            {
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                yield break;
            }

            delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, MaxReconnectDelay.Ticks));
        }
    }

    // ---- Plumbing -----------------------------------------------------------------------------

    private async Task<HttpResponseMessage> OpenEventsAsync(long? after, CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, Url("events"));
        request.Headers.Accept.ParseAdd("text/event-stream");
        if (after is { } position)
        {
            request.Headers.Add("Last-Event-ID", position.ToString(CultureInfo.InvariantCulture));
        }

        HttpResponseMessage response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            using (response)
            {
                throw await FailureAsync(response, cancellationToken).ConfigureAwait(false);
            }
        }

        return response;
    }

    /// <summary>The next event, or <see langword="false"/> when the stream ended or the connection dropped.</summary>
    private static async Task<bool> NextAsync(IAsyncEnumerator<SseItem<string>> items, CancellationToken cancellationToken)
    {
        try
        {
            return await items.MoveNextAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is IOException or HttpRequestException)
        {
            return false;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    private async Task<T> GetAsync<T>(string path, JsonTypeInfo<T> type, CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await _http.GetAsync(Url(path), cancellationToken).ConfigureAwait(false);
        return await ReadAsync(response, type, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Sends a command without a body: <see langword="true"/> on success, <see langword="false"/> on 404.</summary>
    private async Task<bool> CommandAsync(HttpMethod method, string path, CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = new(method, Url(path));
        using HttpResponseMessage response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }

        if (!response.IsSuccessStatusCode)
        {
            throw await FailureAsync(response, cancellationToken).ConfigureAwait(false);
        }

        return true;
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, JsonTypeInfo<T> type, CancellationToken cancellationToken)
    {
        if (!response.IsSuccessStatusCode)
        {
            throw await FailureAsync(response, cancellationToken).ConfigureAwait(false);
        }

        return await response.Content.ReadFromJsonAsync(type, cancellationToken).ConfigureAwait(false)
            ?? throw new HttpRequestException("The server sent an empty response.", null, response.StatusCode);
    }

    /// <summary>An exception for a failed response, with the problem details' detail (or title) as its message when there are any.</summary>
    private static async Task<HttpRequestException> FailureAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        string reason = await ProblemDetailAsync(response, cancellationToken).ConfigureAwait(false)
            ?? response.ReasonPhrase
            ?? "The request failed.";
        return new HttpRequestException(
            $"The Novis API answered {(int)response.StatusCode} ({response.StatusCode}) to {response.RequestMessage?.Method} {response.RequestMessage?.RequestUri}: {reason}",
            null,
            response.StatusCode);
    }

    private static async Task<string?> ProblemDetailAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentType?.MediaType is not ("application/problem+json" or "application/json"))
        {
            return null;
        }

        try
        {
            using JsonDocument problem = await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false),
                cancellationToken: cancellationToken).ConfigureAwait(false);
            JsonElement root = problem.RootElement;
            return root.ValueKind != JsonValueKind.Object ? null
                : root.TryGetProperty("detail", out JsonElement detail) && detail.ValueKind == JsonValueKind.String ? detail.GetString()
                : root.TryGetProperty("title", out JsonElement title) && title.ValueKind == JsonValueKind.String ? title.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private Uri Url(string relative) => new(_root, relative);

    /// <summary>The path of one job. Job names are escaped; a name containing '/' can't be addressed (ASP.NET Core leaves %2F encoded in routes).</summary>
    private static string Job(string jobName)
    {
        ArgumentException.ThrowIfNullOrEmpty(jobName);
        return "jobs/" + Uri.EscapeDataString(jobName);
    }

    /// <summary>A relative path with escaped query parameters; parameters without a value are left out.</summary>
    private sealed class Query(string path)
    {
        private readonly StringBuilder _text = new(path);
        private bool _first = true;

        public Query Add(string name, string? value)
        {
            if (!string.IsNullOrEmpty(value))
            {
                _text.Append(_first ? '?' : '&').Append(name).Append('=').Append(Uri.EscapeDataString(value));
                _first = false;
            }

            return this;
        }

        public override string ToString() => _text.ToString();
    }
}
