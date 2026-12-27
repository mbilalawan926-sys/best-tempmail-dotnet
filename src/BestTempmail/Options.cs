using System;
using System.Collections.Generic;
using System.Globalization;

namespace BestTempmail
{
    /// <summary>Which end of the inbox a listing starts from.</summary>
    public enum MessageOrder
    {
        /// <summary>Newest first (the default).</summary>
        Newest,
        /// <summary>Oldest first.</summary>
        Oldest,
    }

    /// <summary>
    /// Filters and paging for <see cref="TempMailClient.ListMessagesAsync"/>. Every property is
    /// optional and they combine with AND, on the server.
    /// <code>new ListOptions { From = "github", HasCode = true, Limit = 10 }</code>
    /// </summary>
    public sealed class ListOptions
    {
        /// <summary>Largest page the server allows.</summary>
        public const int MaxLimit = 200;

        /// <summary>Furthest offset the server allows.</summary>
        public const int MaxOffset = 5000;

        /// <summary>Page size, 1 to 200.</summary>
        public int? Limit { get; set; }

        /// <summary>Messages to skip, 0 to 5000.</summary>
        public int? Offset { get; set; }

        /// <summary>Which end of the inbox to start from.</summary>
        public MessageOrder? Order { get; set; }

        /// <summary>Sender contains this, case-insensitive.</summary>
        public string? From { get; set; }

        /// <summary>Subject contains this.</summary>
        public string? Subject { get; set; }

        /// <summary>Full text across sender, subject and decoded body.</summary>
        public string? Query { get; set; }

        /// <summary>To or Cc contains this. With plus-addressing, "+signup" finds mail sent to you+signup@...</summary>
        public string? To { get; set; }

        /// <summary>Decoded body only.</summary>
        public string? Body { get; set; }

        /// <summary>Leave out messages whose sender contains this.</summary>
        public string? ExcludeFrom { get; set; }

        /// <summary>Leave out messages whose subject contains this.</summary>
        public string? ExcludeSubject { get; set; }

        /// <summary>Any attachment's file name contains this.</summary>
        public string? AttachmentName { get; set; }

        /// <summary>Any attachment's MIME type contains this, such as "pdf" or "image/".</summary>
        public string? AttachmentType { get; set; }

        /// <summary>Only messages with (true) or without (false) attachments.</summary>
        public bool? HasAttachments { get; set; }

        /// <summary>Only messages that hold a verification code. Skips welcome emails.</summary>
        public bool? HasCode { get; set; }

        /// <summary>Only messages with a link to click (confirm, verify, reset).</summary>
        public bool? HasLink { get; set; }

        /// <summary>Message Date header at or after this.</summary>
        public DateTimeOffset? Since { get; set; }

        /// <summary>Message Date header at or before this.</summary>
        public DateTimeOffset? Until { get; set; }

        /// <summary>True when these options narrow the result, as opposed to only paging it.</summary>
        public bool IsFiltering => FilterPairs().Count > 0;

        internal bool HasPaging => Limit.HasValue || Offset.HasValue || Order.HasValue;

        internal ListOptions Copy() => (ListOptions)MemberwiseClone();

        internal List<KeyValuePair<string, string>> FilterPairs()
        {
            var q = new List<KeyValuePair<string, string>>();
            void Text(string k, string? v)
            {
                if (string.IsNullOrEmpty(v)) return;
                if (v!.Length > 200) throw new ArgumentException($"{k} is longer than 200 characters");
                q.Add(new KeyValuePair<string, string>(k, v));
            }
            void Flag(string k, bool? v) { if (v.HasValue) q.Add(new KeyValuePair<string, string>(k, v.Value ? "true" : "false")); }
            void Time(string k, DateTimeOffset? v)
            {
                if (v.HasValue) q.Add(new KeyValuePair<string, string>(k, v.Value.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)));
            }
            Text("from", From);
            Text("subject", Subject);
            Text("q", Query);
            Text("to", To);
            Text("body", Body);
            Text("exclude_from", ExcludeFrom);
            Text("exclude_subject", ExcludeSubject);
            Text("attachment_name", AttachmentName);
            Text("attachment_type", AttachmentType);
            Flag("has_attachments", HasAttachments);
            Flag("has_code", HasCode);
            Flag("has_link", HasLink);
            Time("since", Since);
            Time("until", Until);
            return q;
        }

        internal List<KeyValuePair<string, string>> ToQuery()
        {
            var q = new List<KeyValuePair<string, string>>();
            if (Limit.HasValue)
            {
                if (Limit < 1 || Limit > MaxLimit) throw new ArgumentOutOfRangeException(nameof(Limit), $"limit must be between 1 and {MaxLimit}, got {Limit}");
                q.Add(new KeyValuePair<string, string>("limit", Limit.Value.ToString(CultureInfo.InvariantCulture)));
            }
            if (Offset.HasValue)
            {
                if (Offset < 0 || Offset > MaxOffset) throw new ArgumentOutOfRangeException(nameof(Offset), $"offset must be between 0 and {MaxOffset}, got {Offset}");
                q.Add(new KeyValuePair<string, string>("offset", Offset.Value.ToString(CultureInfo.InvariantCulture)));
            }
            if (Order.HasValue) q.Add(new KeyValuePair<string, string>("order", Order == MessageOrder.Oldest ? "oldest" : "newest"));
            q.AddRange(FilterPairs());
            return q;
        }
    }

    /// <summary>
    /// Options for the wait helpers: a total timeout plus the filters that decide which message
    /// counts. Setting a filter matters more than it looks: without one the first message to
    /// arrive wins, and in a real signup a welcome email often beats the verification email.
    /// </summary>
    public sealed class WaitOptions
    {
        /// <summary>How long the wait helpers wait when not told.</summary>
        public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(60);

        /// <summary>Total time to wait, across however many requests that takes.</summary>
        public TimeSpan Timeout { get; set; } = DefaultTimeout;

        /// <summary>Filters only; Limit, Offset and Order are rejected.</summary>
        public ListOptions? Filter { get; set; }
    }

    /// <summary>Customises a new inbox. Every property is optional.</summary>
    public sealed class CreateInboxOptions
    {
        /// <summary>
        /// The local part. A guessable one on a keyless inbox is readable by anyone who guesses it;
        /// with a key the inbox is private to that key.
        /// </summary>
        public string? Username { get; set; }

        /// <summary>One domain from <see cref="TempMailClient.GetDomainsAsync"/>. Fetch rather than hardcode.</summary>
        public string? Domain { get; set; }

        /// <summary>
        /// Capped by the plan: 2 hours Free, 7 days Developer, 30 days Pro. Asking for more does not
        /// fail; see <see cref="Inbox.Note"/>.
        /// </summary>
        public int? LifetimeMinutes { get; set; }
    }

    /// <summary>Settings for a <see cref="TempMailClient"/>.</summary>
    public sealed class TempMailClientOptions
    {
        /// <summary>The production API.</summary>
        public const string DefaultBaseUrl = "https://api.best-tempmail.com/v1";

        /// <summary>
        /// Sent as x-api-key. Without one the free tier applies: 3 inboxes per day per IP, and code
        /// and link extraction answer 402. Read it from the environment rather than writing it in code.
        /// </summary>
        public string? ApiKey { get; set; }

        /// <summary>Points at another host, for testing against a mock.</summary>
        public string BaseUrl { get; set; } = DefaultBaseUrl;

        /// <summary>
        /// Time allowed for one HTTP request. Keep it above 55 seconds, the longest a single long
        /// poll holds the connection, or a wait is cut off mid-poll and looks like a network fault.
        /// </summary>
        public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(90);
    }
}
