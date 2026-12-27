using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BestTempmail
{
    /// <summary>
    /// Reads the two timestamp formats this API uses. Message dates arrive as RFC 3339
    /// ("2026-07-04T20:01:00.000Z"). Inbox created_at and expires_at arrive as
    /// "2026-11-17 14:03:38", with a space and no zone. That second form is UTC, verified rather
    /// than assumed: an inbox created at 19:03:38 Pakistan time (UTC+5) reported 14:03:38.
    /// Reading it as local time would put every expiry five hours out.
    /// </summary>
    public sealed class ApiTimeConverter : JsonConverter<DateTimeOffset?>
    {
        /// <summary>Parses either format. Returns null for null or an empty string.</summary>
        public static DateTimeOffset? Parse(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            var t = text!.Trim();
            if (t.Length == 19 && t[10] == ' ' &&
                DateTime.TryParseExact(t, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var utc))
            {
                return new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc));
            }
            if (DateTimeOffset.TryParse(t, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto))
            {
                return dto.ToUniversalTime();
            }
            throw new TempMailException($"cannot parse time \"{t}\"");
        }

        /// <inheritdoc/>
        public override DateTimeOffset? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Null) return null;
            return Parse(reader.GetString());
        }

        /// <inheritdoc/>
        public override void Write(Utf8JsonWriter writer, DateTimeOffset? value, JsonSerializerOptions options)
        {
            if (value.HasValue) writer.WriteStringValue(value.Value.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture));
            else writer.WriteNullValue();
        }
    }

    /// <summary>A newly created inbox.</summary>
    public sealed class Inbox
    {
        /// <summary>The address, such as abc@linsal.site.</summary>
        [JsonPropertyName("address")] public string Address { get; set; } = "";

        /// <summary>When it was created, UTC.</summary>
        [JsonPropertyName("created_at"), JsonConverter(typeof(ApiTimeConverter))] public DateTimeOffset? CreatedAt { get; set; }

        /// <summary>When it expires, UTC.</summary>
        [JsonPropertyName("expires_at"), JsonConverter(typeof(ApiTimeConverter))] public DateTimeOffset? ExpiresAt { get; set; }

        /// <summary>The lifetime actually granted.</summary>
        [JsonPropertyName("lifetime_minutes")] public int? LifetimeMinutes { get; set; }

        /// <summary>
        /// Set when the server could not honour the request exactly, most often a lifetime above the
        /// plan's maximum. The inbox is created at the maximum rather than failing, so this is the
        /// only warning it expires sooner.
        /// </summary>
        [JsonPropertyName("note")] public string? Note { get; set; }

        /// <inheritdoc/>
        public override string ToString() => $"Inbox({Address})";
    }

    /// <summary>An existing inbox's metadata.</summary>
    public sealed class InboxInfo
    {
        /// <summary>The address.</summary>
        [JsonPropertyName("address")] public string Address { get; set; } = "";

        /// <summary>When it was created, UTC.</summary>
        [JsonPropertyName("created_at"), JsonConverter(typeof(ApiTimeConverter))] public DateTimeOffset? CreatedAt { get; set; }

        /// <summary>When it expires, UTC.</summary>
        [JsonPropertyName("expires_at"), JsonConverter(typeof(ApiTimeConverter))] public DateTimeOffset? ExpiresAt { get; set; }

        /// <summary>How many messages it holds.</summary>
        [JsonPropertyName("message_count")] public int MessageCount { get; set; }
    }

    /// <summary>The outcome of creating several inboxes in one call.</summary>
    public sealed class BulkResult
    {
        /// <summary>How many were created.</summary>
        [JsonPropertyName("count")] public int Count { get; set; }

        /// <summary>How many requests the batch cost: one per inbox.</summary>
        [JsonPropertyName("quota_charged")] public int QuotaCharged { get; set; }

        /// <summary>The inboxes.</summary>
        [JsonPropertyName("inboxes")] public List<Inbox> Inboxes { get; set; } = new List<Inbox>();

        /// <summary>Just the addresses, which is usually what a test fixture wants.</summary>
        [JsonIgnore] public IReadOnlyList<string> Addresses => Inboxes.Select(i => i.Address).ToList();
    }

    /// <summary>A message as it appears in a listing: headers only, no body.</summary>
    public class MessageSummary
    {
        /// <summary>The message id.</summary>
        [JsonPropertyName("id")] public string Id { get; set; } = "";

        /// <summary>The From header.</summary>
        [JsonPropertyName("from")] public string? From { get; set; }

        /// <summary>The Subject header.</summary>
        [JsonPropertyName("subject")] public string? Subject { get; set; }

        /// <summary>The To header as received.</summary>
        [JsonPropertyName("to")] public string? To { get; set; }

        /// <summary>The message's own Date header, not the time it was received.</summary>
        [JsonPropertyName("date"), JsonConverter(typeof(ApiTimeConverter))] public DateTimeOffset? Date { get; set; }

        /// <summary>Whether it carries attachments.</summary>
        [JsonPropertyName("has_attachments")] public bool HasAttachments { get; set; }
    }

    /// <summary>
    /// Attachment metadata. Visible on every plan; <see cref="Downloadable"/> says whether the
    /// current key may fetch the bytes.
    /// </summary>
    public sealed class Attachment
    {
        /// <summary>What <see cref="TempMailClient.DownloadAttachmentAsync(string, string, int, System.Threading.CancellationToken)"/> takes: the server's number, not the position in the list.</summary>
        [JsonPropertyName("index")] public int Index { get; set; }

        /// <summary>The file name.</summary>
        [JsonPropertyName("filename")] public string? Filename { get; set; }

        /// <summary>The content type, such as application/pdf.</summary>
        [JsonPropertyName("mime")] public string? Mime { get; set; }

        /// <summary>Size in bytes.</summary>
        [JsonPropertyName("size")] public long Size { get; set; }

        /// <summary>Whether the current key may download it.</summary>
        [JsonPropertyName("downloadable")] public bool Downloadable { get; set; }

        /// <summary>The plan needed when not downloadable, such as "pro".</summary>
        [JsonPropertyName("requires_plan")] public string? RequiresPlan { get; set; }
    }

    /// <summary>A full message.</summary>
    public sealed class Message : MessageSummary
    {
        /// <summary>The decoded plain-text body.</summary>
        [JsonPropertyName("text")] public string? Text { get; set; }

        /// <summary>The HTML body.</summary>
        [JsonPropertyName("html")] public string? Html { get; set; }

        /// <summary>Attachment metadata.</summary>
        [JsonPropertyName("attachments")] public List<Attachment> Attachments { get; set; } = new List<Attachment>();
    }

    /// <summary>A page of messages plus what is needed to interpret it.</summary>
    public sealed class MessageList
    {
        /// <summary>The inbox.</summary>
        [JsonPropertyName("address")] public string? Address { get; set; }

        /// <summary>The messages, newest first unless order=oldest.</summary>
        [JsonPropertyName("messages")] public List<MessageSummary> Messages { get; set; } = new List<MessageSummary>();

        /// <summary>Page size used.</summary>
        [JsonPropertyName("limit")] public int Limit { get; set; }

        /// <summary>Offset used.</summary>
        [JsonPropertyName("offset")] public int Offset { get; set; }

        /// <summary>Messages in this page.</summary>
        [JsonPropertyName("returned")] public int Returned { get; set; }

        /// <summary>Whether another page exists.</summary>
        [JsonPropertyName("has_more")] public bool HasMore { get; set; }

        /// <summary>Messages examined to build this page.</summary>
        [JsonPropertyName("scanned")] public int Scanned { get; set; }

        /// <summary>
        /// True when the search stopped at its ceiling with the page unfilled. Empty with this false
        /// means nothing matches, definitively. Empty with it true means a match may exist further
        /// back: narrow the filter or set Since.
        /// </summary>
        [JsonPropertyName("scan_limit_reached")] public bool ScanLimitReached { get; set; }
    }

    /// <summary>One scored candidate code.</summary>
    public sealed class OtpCandidate
    {
        /// <summary>The code.</summary>
        [JsonPropertyName("code")] public string Code { get; set; } = "";

        /// <summary>Its score; higher is more likely.</summary>
        [JsonPropertyName("score")] public double Score { get; set; }
    }

    /// <summary>An extracted verification code.</summary>
    public sealed class Otp
    {
        /// <summary>The message it came from.</summary>
        [JsonPropertyName("message_id")] public string MessageId { get; set; } = "";

        /// <summary>
        /// Null when nothing scored highly enough. Check <see cref="Confidence"/> and
        /// <see cref="Candidates"/> rather than trusting a low-confidence code.
        /// </summary>
        [JsonPropertyName("code")] public string? Code { get; set; }

        /// <summary>"high", "medium", "low" or "none".</summary>
        [JsonPropertyName("confidence")] public string Confidence { get; set; } = "";

        /// <summary>Other numbers considered, highest score first.</summary>
        [JsonPropertyName("candidates")] public List<OtpCandidate> Candidates { get; set; } = new List<OtpCandidate>();
    }

    /// <summary>One link found in a message.</summary>
    public sealed class Link
    {
        /// <summary>The URL as written in the message.</summary>
        [JsonPropertyName("url")] public string Url { get; set; } = "";

        /// <summary>The real destination when <see cref="Url"/> is a click tracker.</summary>
        [JsonPropertyName("unwrapped_url")] public string? UnwrappedUrl { get; set; }

        /// <summary>The link text.</summary>
        [JsonPropertyName("text")] public string? Text { get; set; }

        /// <summary>action, unsubscribe, social, legal, tracking, view_in_browser or other.</summary>
        [JsonPropertyName("type")] public string? Type { get; set; }

        /// <summary>Its score; higher is more likely the call to action.</summary>
        [JsonPropertyName("score")] public double Score { get; set; }

        /// <summary>The real target: the unwrapped URL when the link goes through a click tracker, otherwise the URL.</summary>
        [JsonIgnore] public string Destination => string.IsNullOrEmpty(UnwrappedUrl) ? Url : UnwrappedUrl!;
    }

    /// <summary>Every link in a message, and the one it wants clicked.</summary>
    public sealed class Links
    {
        /// <summary>The message it came from.</summary>
        [JsonPropertyName("message_id")] public string MessageId { get; set; } = "";

        /// <summary>The call to action, or null when none scored highly enough.</summary>
        [JsonPropertyName("action_url")] public string? ActionUrl { get; set; }

        /// <summary>The extractor's confidence.</summary>
        [JsonPropertyName("confidence")] public string Confidence { get; set; } = "";

        /// <summary>All links found.</summary>
        [JsonPropertyName("links")] public List<Link> All { get; set; } = new List<Link>();

        /// <summary>Only the links typed as the call to action, highest score first.</summary>
        [JsonIgnore] public IReadOnlyList<Link> ActionLinks => All.Where(l => l.Type == "action").ToList();
    }

    /// <summary>The request quota for the current hour.</summary>
    public sealed class HourlyQuota
    {
        /// <summary>Requests allowed per hour.</summary>
        [JsonPropertyName("limit")] public int Limit { get; set; }

        /// <summary>Used so far this hour.</summary>
        [JsonPropertyName("used")] public int Used { get; set; }

        /// <summary>Left this hour.</summary>
        [JsonPropertyName("remaining")] public int Remaining { get; set; }

        /// <summary>Seconds until the window resets.</summary>
        [JsonPropertyName("resets_in_seconds")] public int ResetsInSeconds { get; set; }
    }

    /// <summary>The caller's plan, quota and subscription.</summary>
    public sealed class Usage
    {
        /// <summary>free, developer, founders or pro.</summary>
        [JsonPropertyName("plan")] public string Plan { get; set; } = "";

        /// <summary>Whether the key is a paid one.</summary>
        [JsonPropertyName("paid")] public bool Paid { get; set; }

        /// <summary>The current hour's quota.</summary>
        [JsonPropertyName("hourly")] public HourlyQuota? Hourly { get; set; }

        /// <summary>Everything else the server sent (key, subscription, upgrade link).</summary>
        [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    }

    /// <summary>The result of registering a webhook.</summary>
    public sealed class WebhookRegistration
    {
        /// <summary>The URL deliveries go to.</summary>
        [JsonPropertyName("url")] public string Url { get; set; } = "";

        /// <summary>Signs every delivery and is shown exactly once. Store it now.</summary>
        [JsonPropertyName("secret")] public string Secret { get; set; } = "";

        /// <summary>Any note from the server.</summary>
        [JsonPropertyName("note")] public string? Note { get; set; }

        /// <summary>The secret stays out of this, for the same reason as the API key.</summary>
        public override string ToString() => $"WebhookRegistration({Url}, secret hidden)";
    }

    /// <summary>A webhook delivery's payload.</summary>
    public sealed class WebhookEvent
    {
        /// <summary>The event name, such as message.received.</summary>
        [JsonPropertyName("event")] public string Event { get; set; } = "";

        /// <summary>Unix time of the delivery.</summary>
        [JsonPropertyName("timestamp")] public long Timestamp { get; set; }

        /// <summary>The inbox the mail arrived at.</summary>
        [JsonPropertyName("address")] public string Address { get; set; } = "";

        /// <summary>The message summary.</summary>
        [JsonPropertyName("message")] public MessageSummary Message { get; set; } = new MessageSummary();
    }

    /// <summary>A downloaded attachment.</summary>
    public sealed class AttachmentFile
    {
        internal AttachmentFile(string? filename, string? contentType, byte[] data)
        {
            Filename = filename;
            ContentType = contentType;
            Data = data;
        }

        /// <summary>From the Content-Disposition header, or null when the server sent none.</summary>
        public string? Filename { get; }

        /// <summary>The content type.</summary>
        public string? ContentType { get; }

        /// <summary>The bytes.</summary>
        public byte[] Data { get; }

        /// <inheritdoc/>
        public override string ToString() => $"AttachmentFile({Filename}, {Data.Length} bytes)";
    }
}
