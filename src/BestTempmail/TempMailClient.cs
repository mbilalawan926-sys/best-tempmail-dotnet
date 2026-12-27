using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace BestTempmail
{
    /// <summary>
    /// Talks to the best-tempmail API. Create one and share it: it is thread-safe and reuses
    /// connections.
    /// <code>
    /// using var client = new TempMailClient(Environment.GetEnvironmentVariable("BTM_API_KEY"));
    /// await using var inbox = await client.CreateTestInboxAsync();
    /// // sign up with inbox.Address ...
    /// var code = await client.WaitForCodeAsync(inbox.Address,
    ///     new WaitOptions { Filter = new ListOptions { Subject = "verify" } });
    /// </code>
    /// </summary>
    public sealed class TempMailClient : IDisposable
    {
        /// <summary>The library version, sent in the User-Agent.</summary>
        public const string Version = "1.0.1";

        /// <summary>The most inboxes one <see cref="CreateInboxesAsync"/> call may ask for.</summary>
        public const int MaxBulkInboxes = 50;

        // The server caps one long poll at 55 seconds; asking for 50 leaves room.
        private const int MaxServerWaitSeconds = 50;
        // Gap between polls when a filter is set and the long poll cannot be used.
        private static readonly TimeSpan FilteredPollInterval = TimeSpan.FromSeconds(2);
        // A 429 inside a wait with no Retry-After pauses this long; a longer Retry-After than
        // MaxBackoff is a real limit (the free daily cap, say) and is thrown.
        private static readonly TimeSpan DefaultBackoff = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(30);

        private static readonly JsonSerializerOptions Json = new JsonSerializerOptions();

        private readonly string? _apiKey;
        private readonly string _baseUrl;
        private readonly TimeSpan _requestTimeout;
        private readonly HttpClient _http;
        private readonly bool _ownsHttp;

        /// <summary>A client for the production API. Pass null for the free tier.</summary>
        public TempMailClient(string? apiKey) : this(new TempMailClientOptions { ApiKey = apiKey }) { }

        /// <summary>A client with the given settings.</summary>
        public TempMailClient(TempMailClientOptions options) : this(options, null) { }

        /// <summary>
        /// A client that sends through your own <see cref="HttpClient"/> (for a proxy, or
        /// IHttpClientFactory). That client is not disposed by this one.
        /// </summary>
        public TempMailClient(TempMailClientOptions options, HttpClient? httpClient)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            _apiKey = string.IsNullOrEmpty(options.ApiKey) ? null : options.ApiKey;
            _baseUrl = options.BaseUrl.TrimEnd('/');
            _requestTimeout = options.RequestTimeout;
            if (httpClient != null)
            {
                _http = httpClient;
                _ownsHttp = false;
            }
            else
            {
                // Timeouts are applied per request below, so one client serves short calls and
                // long polls alike.
                _http = new HttpClient { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
                _ownsHttp = true;
            }
        }

        /// <summary>The key never appears here: test runners print objects when something fails.</summary>
        public override string ToString() => $"TempMailClient({_baseUrl}, key={(_apiKey == null ? "none" : "set")})";

        /// <inheritdoc/>
        public void Dispose()
        {
            if (_ownsHttp) _http.Dispose();
        }

        // ------------------------------------------------------------- inboxes

        /// <summary>Creates one inbox. Every option is optional.</summary>
        public async Task<Inbox> CreateInboxAsync(CreateInboxOptions? options = null, CancellationToken cancellationToken = default)
        {
            var body = new Dictionary<string, object>();
            if (!string.IsNullOrEmpty(options?.Username)) body["username"] = options!.Username!;
            if (!string.IsNullOrEmpty(options?.Domain)) body["domain"] = options!.Domain!;
            if (options?.LifetimeMinutes != null) body["lifetime_minutes"] = options.LifetimeMinutes.Value;
            var inbox = await CallAsync<Inbox>(HttpMethod.Post, "/inboxes", null, body.Count == 0 ? null : body, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrEmpty(inbox.Address)) throw new TempMailException("inbox created but the response carried no address");
            return inbox;
        }

        /// <summary>Creates up to 50 inboxes in one call, one per parallel test. Paid plans; each costs one request of quota.</summary>
        public Task<BulkResult> CreateInboxesAsync(int count, string? domain = null, int? lifetimeMinutes = null, CancellationToken cancellationToken = default)
        {
            if (count < 1 || count > MaxBulkInboxes)
                throw new ArgumentOutOfRangeException(nameof(count), $"count must be between 1 and {MaxBulkInboxes}, got {count}");
            var body = new Dictionary<string, object> { ["count"] = count };
            if (!string.IsNullOrEmpty(domain)) body["domain"] = domain!;
            if (lifetimeMinutes.HasValue) body["lifetime_minutes"] = lifetimeMinutes.Value;
            return CallAsync<BulkResult>(HttpMethod.Post, "/inboxes/bulk", null, body, cancellationToken);
        }

        /// <summary>An existing inbox's metadata.</summary>
        public Task<InboxInfo> GetInboxAsync(string address, CancellationToken cancellationToken = default) =>
            CallAsync<InboxInfo>(HttpMethod.Get, "/inboxes/" + Esc(address), null, null, cancellationToken);

        /// <summary>
        /// Deletes an inbox and its messages. Deleting one that has already expired or been deleted
        /// is not an error, so this is safe in cleanup code.
        /// </summary>
        public async Task DeleteInboxAsync(string address, CancellationToken cancellationToken = default)
        {
            try
            {
                await CallAsync<JsonElement>(HttpMethod.Delete, "/inboxes/" + Esc(address), null, null, cancellationToken).ConfigureAwait(false);
            }
            catch (ApiException e) when (e.IsNotFound)
            {
                // already gone
            }
        }

        /// <summary>
        /// Creates an inbox that deletes itself when disposed. Use with <c>await using</c>; the inbox
        /// is deleted even when the test throws, and a failure to tidy up never hides its result.
        /// </summary>
        public async Task<TestInbox> CreateTestInboxAsync(CreateInboxOptions? options = null, CancellationToken cancellationToken = default) =>
            new TestInbox(this, await CreateInboxAsync(options, cancellationToken).ConfigureAwait(false));

        /// <summary>Domains inboxes can be created on. Fetch rather than hardcode: it changes.</summary>
        public async Task<IReadOnlyList<string>> GetDomainsAsync(CancellationToken cancellationToken = default)
        {
            var v = await CallAsync<JsonElement>(HttpMethod.Get, "/domains", null, null, cancellationToken).ConfigureAwait(false);
            var list = new List<string>();
            if (v.ValueKind == JsonValueKind.Object && v.TryGetProperty("domains", out var d) && d.ValueKind == JsonValueKind.Array)
                foreach (var e in d.EnumerateArray()) if (e.ValueKind == JsonValueKind.String) list.Add(e.GetString()!);
            return list;
        }

        // ------------------------------------------------------------ messages

        /// <summary>Lists messages as summaries, without bodies.</summary>
        public Task<MessageList> ListMessagesAsync(string address, ListOptions? options = null, CancellationToken cancellationToken = default) =>
            CallAsync<MessageList>(HttpMethod.Get, $"/inboxes/{Esc(address)}/messages", (options ?? new ListOptions()).ToQuery(), null, cancellationToken);

        /// <summary>One full message, body and attachment metadata included.</summary>
        public async Task<Message> GetMessageAsync(string address, string id, CancellationToken cancellationToken = default)
        {
            var w = await CallAsync<MessageWrapper>(HttpMethod.Get, $"/inboxes/{Esc(address)}/messages/{Esc(id)}", null, null, cancellationToken).ConfigureAwait(false);
            return w.Message ?? throw new TempMailException("the response carried no message");
        }

        /// <summary>
        /// The verification code in a message. Paid plans. When nothing scores highly enough, the
        /// code is null: data, not an error.
        /// </summary>
        public Task<Otp> GetOtpAsync(string address, string id, CancellationToken cancellationToken = default) =>
            CallAsync<Otp>(HttpMethod.Get, $"/inboxes/{Esc(address)}/messages/{Esc(id)}/otp", null, null, cancellationToken);

        /// <summary>Every link in a message, and the one it wants clicked. Paid plans.</summary>
        public Task<Links> GetLinksAsync(string address, string id, CancellationToken cancellationToken = default) =>
            CallAsync<Links>(HttpMethod.Get, $"/inboxes/{Esc(address)}/messages/{Esc(id)}/links", null, null, cancellationToken);

        /// <summary>Downloads an attachment's bytes by the server's index.</summary>
        public async Task<AttachmentFile> DownloadAttachmentAsync(string address, string id, int index, CancellationToken cancellationToken = default)
        {
            if (index < 0) throw new ArgumentOutOfRangeException(nameof(index), $"attachment index must not be negative, got {index}");
            using var res = await SendAsync(HttpMethod.Get, $"/inboxes/{Esc(address)}/messages/{Esc(id)}/attachments/{index}", null, null, cancellationToken).ConfigureAwait(false);
            var bytes = await res.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            var cd = res.Content.Headers.ContentDisposition;
            var name = cd?.FileNameStar ?? cd?.FileName?.Trim('"');
            return new AttachmentFile(string.IsNullOrEmpty(name) ? null : name, res.Content.Headers.ContentType?.MediaType, bytes);
        }

        /// <summary>
        /// Downloads an attachment you already have the metadata for. Checks the plan first, so a
        /// refusal names the file and the plan instead of arriving as a bare 402 after a round trip.
        /// </summary>
        public Task<AttachmentFile> DownloadAttachmentAsync(string address, string messageId, Attachment attachment, CancellationToken cancellationToken = default)
        {
            if (attachment == null) throw new ArgumentNullException(nameof(attachment));
            if (!attachment.Downloadable)
            {
                var plan = string.IsNullOrEmpty(attachment.RequiresPlan) ? "a higher" : attachment.RequiresPlan;
                throw new TempMailException($"\"{attachment.Filename}\" is not downloadable on this plan (needs {plan})");
            }
            return DownloadAttachmentAsync(address, messageId, attachment.Index, cancellationToken);
        }

        // --------------------------------------------------------------- waits

        /// <summary>
        /// Waits for a message and returns its summary, or throws <see cref="NoMessageException"/>.
        /// <para>
        /// It looks at what is ALREADY in the inbox before waiting. The long-poll endpoint signals
        /// mail arriving and cannot see a message that landed before the call; in a test the email
        /// often beats the next line of code.
        /// </para>
        /// <para>
        /// With a filter it polls the listing instead of long-polling, because the long poll cannot
        /// filter. The timeout is the caller's, honoured across as many 55-second polls as it takes.
        /// </para>
        /// </summary>
        public async Task<MessageSummary> WaitForMessageAsync(string address, WaitOptions? options = null, CancellationToken cancellationToken = default)
        {
            var o = options ?? new WaitOptions();
            var filter = o.Filter?.Copy() ?? new ListOptions();
            if (filter.HasPaging) throw new ArgumentException("wait options take filters only, not Limit, Offset or Order");
            filter.Limit = 1;
            var query = filter.ToQuery();
            var path = $"/inboxes/{Esc(address)}/messages";
            var clock = Stopwatch.StartNew();

            // A short 429 (too many waits open on one key, normal when tests run in parallel)
            // means "try again in a moment", not "give up": pause for its Retry-After within the
            // timeout and go round again. Longer limits are thrown.
            async Task PauseIfBusyAsync(ApiException e)
            {
                var pause = e.RetryAfter ?? DefaultBackoff;
                if (e.Status != 429 || pause > MaxBackoff) throw e;
                var left = o.Timeout - clock.Elapsed;
                if (left > TimeSpan.Zero)
                    await Task.Delay(left < pause ? left : pause, cancellationToken).ConfigureAwait(false);
            }

            try
            {
                var first = await CallAsync<MessageList>(HttpMethod.Get, path, query, null, cancellationToken).ConfigureAwait(false);
                if (first.Messages.Count > 0) return first.Messages[0];
            }
            catch (ApiException e) when (e.Status == 429)
            {
                await PauseIfBusyAsync(e).ConfigureAwait(false);
            }

            var filtered = filter.IsFiltering;
            while (true)
            {
                var left = o.Timeout - clock.Elapsed;
                if (left <= TimeSpan.Zero) break;
                try
                {
                    if (filtered)
                    {
                        await Task.Delay(left < FilteredPollInterval ? left : FilteredPollInterval, cancellationToken).ConfigureAwait(false);
                        var page = await CallAsync<MessageList>(HttpMethod.Get, path, query, null, cancellationToken).ConfigureAwait(false);
                        if (page.Messages.Count > 0) return page.Messages[0];
                    }
                    else
                    {
                        var secs = Math.Max(1, Math.Min(MaxServerWaitSeconds, (int)Math.Ceiling(left.TotalSeconds)));
                        var m = await WaitOnceAsync(address, secs, cancellationToken).ConfigureAwait(false);
                        if (m != null) return m;
                    }
                }
                catch (ApiException e) when (e.Status == 429)
                {
                    await PauseIfBusyAsync(e).ConfigureAwait(false);
                }
            }
            throw new NoMessageException(string.Format(CultureInfo.InvariantCulture,
                "no matching message arrived at {0} within {1:0.0}s", address, clock.Elapsed.TotalSeconds));
        }

        /// <summary>
        /// The long-poll endpoint on its own: one request, at most 55 seconds. It does NOT see mail
        /// that arrived before the call and cannot filter. Prefer <see cref="WaitForMessageAsync"/>.
        /// </summary>
        public async Task<MessageSummary> WaitRawAsync(string address, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            var secs = Math.Max(1, Math.Min(55, (int)timeout.TotalSeconds));
            return await WaitOnceAsync(address, secs, cancellationToken).ConfigureAwait(false)
                ?? throw new NoMessageException($"no message arrived at {address} within {secs}s");
        }

        /// <summary>Waits for a message and extracts its code. The code may be null if the mail held none.</summary>
        public async Task<Otp> WaitForOtpAsync(string address, WaitOptions? options = null, CancellationToken cancellationToken = default)
        {
            var m = await WaitForMessageAsync(address, options, cancellationToken).ConfigureAwait(false);
            return await GetOtpAsync(address, m.Id, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Waits for a message and returns its code. Throws <see cref="ExtractionException"/> if the
        /// mail came but held no code, rather than returning an empty string your test would type
        /// into the form.
        /// </summary>
        public async Task<string> WaitForCodeAsync(string address, WaitOptions? options = null, CancellationToken cancellationToken = default)
        {
            var otp = await WaitForOtpAsync(address, options, cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(otp.Code)) return otp.Code!;
            throw new ExtractionException($"message {otp.MessageId} arrived but no verification code could be extracted from it (confidence \"{otp.Confidence}\")",
                otp.MessageId, otp.Confidence);
        }

        /// <summary>Waits for a message and returns every link in it.</summary>
        public async Task<Links> WaitForLinksAsync(string address, WaitOptions? options = null, CancellationToken cancellationToken = default)
        {
            var m = await WaitForMessageAsync(address, options, cancellationToken).ConfigureAwait(false);
            return await GetLinksAsync(address, m.Id, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Waits for a message and returns the one link it wants clicked, or throws
        /// <see cref="ExtractionException"/>: following the wrong link fails a test in a way that is
        /// very hard to trace.
        /// </summary>
        public async Task<string> WaitForActionUrlAsync(string address, WaitOptions? options = null, CancellationToken cancellationToken = default)
        {
            var l = await WaitForLinksAsync(address, options, cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(l.ActionUrl)) return l.ActionUrl!;
            throw new ExtractionException($"message {l.MessageId} arrived but no clear call-to-action link was found in it (confidence \"{l.Confidence}\")",
                l.MessageId, l.Confidence);
        }

        // ------------------------------------------------------------- account

        /// <summary>Plan, quota and subscription. Works without a key too.</summary>
        public Task<Usage> GetUsageAsync(CancellationToken cancellationToken = default) =>
            CallAsync<Usage>(HttpMethod.Get, "/usage", null, null, cancellationToken);

        /// <summary>Service statistics.</summary>
        public Task<JsonElement> GetStatsAsync(CancellationToken cancellationToken = default) =>
            CallAsync<JsonElement>(HttpMethod.Get, "/stats", null, null, cancellationToken);

        /// <summary>Health check.</summary>
        public Task<JsonElement> GetHealthAsync(CancellationToken cancellationToken = default) =>
            CallAsync<JsonElement>(HttpMethod.Get, "/health", null, null, cancellationToken);

        // ------------------------------------------------------------ webhooks

        /// <summary>
        /// Registers a URL to receive mail as it arrives. Paid plans. The secret in the result is
        /// shown exactly once: store it.
        /// </summary>
        public Task<WebhookRegistration> RegisterWebhookAsync(string url, CancellationToken cancellationToken = default) =>
            CallAsync<WebhookRegistration>(HttpMethod.Post, "/webhooks", null, new Dictionary<string, object> { ["url"] = url }, cancellationToken);

        /// <summary>The current registration and recent delivery attempts.</summary>
        public Task<JsonElement> GetWebhookAsync(CancellationToken cancellationToken = default) =>
            CallAsync<JsonElement>(HttpMethod.Get, "/webhooks", null, null, cancellationToken);

        /// <summary>Stops deliveries. Not an error when none is registered.</summary>
        public async Task DeleteWebhookAsync(CancellationToken cancellationToken = default)
        {
            try
            {
                await CallAsync<JsonElement>(HttpMethod.Delete, "/webhooks", null, null, cancellationToken).ConfigureAwait(false);
            }
            catch (ApiException e) when (e.IsNotFound)
            {
                // none registered
            }
        }

        // ------------------------------------------------------------ plumbing

        private sealed class MessageWrapper
        {
            [System.Text.Json.Serialization.JsonPropertyName("message")] public Message? Message { get; set; }
        }

        private sealed class WaitResult
        {
            [System.Text.Json.Serialization.JsonPropertyName("message")] public MessageSummary? Message { get; set; }
            [System.Text.Json.Serialization.JsonPropertyName("timed_out")] public bool TimedOut { get; set; }
        }

        private async Task<MessageSummary?> WaitOnceAsync(string address, int secs, CancellationToken ct)
        {
            var w = await CallAsync<WaitResult>(HttpMethod.Get, $"/inboxes/{Esc(address)}/wait",
                new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>("timeout", secs.ToString(CultureInfo.InvariantCulture)) },
                null, ct).ConfigureAwait(false);
            return w.TimedOut ? null : w.Message;
        }

        private async Task<T> CallAsync<T>(HttpMethod method, string path, List<KeyValuePair<string, string>>? query, object? body, CancellationToken ct)
        {
            using var res = await SendAsync(method, path, query, body, ct).ConfigureAwait(false);
            var text = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(text)) text = "{}";
            try
            {
                return JsonSerializer.Deserialize<T>(text, Json)!;
            }
            catch (JsonException e)
            {
                throw new TempMailException($"{method} {path} returned something that could not be read: {e.Message}");
            }
        }

        private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, List<KeyValuePair<string, string>>? query, object? body, CancellationToken ct)
        {
            var url = new StringBuilder(_baseUrl).Append(path);
            if (query != null && query.Count > 0)
            {
                url.Append('?').Append(string.Join("&", query.Select(kv => Esc(kv.Key) + "=" + Esc(kv.Value))));
            }
            using var req = new HttpRequestMessage(method, url.ToString());
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            req.Headers.TryAddWithoutValidation("User-Agent", "best-tempmail-dotnet/" + Version);
            if (_apiKey != null) req.Headers.TryAddWithoutValidation("x-api-key", _apiKey);
            if (body != null) req.Content = new StringContent(JsonSerializer.Serialize(body, Json), Encoding.UTF8, "application/json");

            using var timeout = new CancellationTokenSource(_requestTimeout);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
            HttpResponseMessage res;
            try
            {
                res = await _http.SendAsync(req, HttpCompletionOption.ResponseContentRead, linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TempMailException($"{method} {path} timed out after {_requestTimeout.TotalSeconds:0}s");
            }
            catch (HttpRequestException e)
            {
                throw new TempMailException($"{method} {path}: {e.Message}", e);
            }
            if (!res.IsSuccessStatusCode)
            {
                try { throw await ApiErrorAsync(res).ConfigureAwait(false); }
                finally { res.Dispose(); }
            }
            return res;
        }

        private static async Task<ApiException> ApiErrorAsync(HttpResponseMessage res)
        {
            var raw = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (raw.Length > 65536) raw = raw.Substring(0, 65536);
            string? message = null, requestId = null, upgrade = null;
            try
            {
                using var doc = JsonDocument.Parse(raw);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    string? Str(string k) => doc.RootElement.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String && v.GetString()!.Length > 0 ? v.GetString() : null;
                    message = Str("error") ?? Str("message");
                    requestId = Str("request_id");
                    upgrade = Str("upgrade");
                }
            }
            catch (JsonException)
            {
                // not JSON: fall back to the raw text
            }
            if (message == null)
            {
                var t = raw.Trim();
                message = t.Length > 200 ? t.Substring(0, 200) + "..." : t;
            }
            if (requestId == null && res.Headers.TryGetValues("x-request-id", out var ids)) requestId = ids.FirstOrDefault();
            TimeSpan? retry = res.Headers.RetryAfter?.Delta;
            return new ApiException((int)res.StatusCode, message, requestId, upgrade, retry);
        }

        /// <summary>Percent-encodes everything but unreserved characters, so @ and + survive.</summary>
        internal static string Esc(string value)
        {
            var sb = new StringBuilder();
            foreach (var b in Encoding.UTF8.GetBytes(value))
            {
                var c = (char)b;
                if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '.' || c == '_' || c == '~')
                    sb.Append(c);
                else
                    sb.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }
    }
}
