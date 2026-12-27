using System;

namespace BestTempmail
{
    /// <summary>Base class for everything this library throws.</summary>
    public class TempMailException : Exception
    {
        /// <summary>Creates the exception.</summary>
        public TempMailException(string message) : base(Prefix(message)) { }

        /// <summary>Creates the exception with the error that caused it.</summary>
        public TempMailException(string message, Exception inner) : base(Prefix(message), inner) { }

        private static string Prefix(string m) => m.StartsWith("best-tempmail", StringComparison.Ordinal) ? m : "best-tempmail: " + m;
    }

    /// <summary>The server answered outside the 2xx range.</summary>
    public class ApiException : TempMailException
    {
        /// <summary>Creates the exception.</summary>
        public ApiException(int status, string serverMessage, string? requestId, string? upgrade, TimeSpan? retryAfter)
            : base(Describe(status, serverMessage, requestId, upgrade, retryAfter))
        {
            Status = status;
            ServerMessage = serverMessage;
            RequestId = requestId;
            Upgrade = upgrade;
            RetryAfter = retryAfter;
        }

        /// <summary>The HTTP status.</summary>
        public int Status { get; }

        /// <summary>The server's explanation, or the start of the raw body when it was not JSON.</summary>
        public string ServerMessage { get; }

        /// <summary>Identifies this call in the server's logs. Quote it in a support request.</summary>
        public string? RequestId { get; }

        /// <summary>A link to pricing, when the plan is the reason for the refusal.</summary>
        public string? Upgrade { get; }

        /// <summary>The server's advice on when to try again.</summary>
        public TimeSpan? RetryAfter { get; }

        /// <summary>
        /// The inbox or message does not exist, has expired, or belongs to another key.
        /// The server answers 404 for that last case on purpose: a 403 would confirm the address exists.
        /// </summary>
        public bool IsNotFound => Status == 404;

        /// <summary>Hourly quota, burst limit or concurrent-wait limit. See <see cref="RetryAfter"/>.</summary>
        public bool IsRateLimited => Status == 429;

        /// <summary>The plan does not include this. Retrying will not help.</summary>
        public bool IsPaymentRequired => Status == 402;

        /// <summary>The API key was rejected as invalid or inactive.</summary>
        public bool IsUnauthorized => Status == 401;

        private static string Describe(int status, string msg, string? id, string? upgrade, TimeSpan? retry)
        {
            var s = "best-tempmail: " + status;
            if (!string.IsNullOrEmpty(msg)) s += ": " + msg;
            if (retry.HasValue) s += $" (retry after {(int)retry.Value.TotalSeconds}s)";
            if (upgrade != null) s += $" (see {upgrade})";
            if (id != null) s += $" [request {id}]";
            return s;
        }
    }

    /// <summary>
    /// A wait expired with nothing matching. An exception rather than null on purpose: in a test,
    /// no email arriving is a failure, and a null invites the caller to carry on and dereference it
    /// far from the cause.
    /// </summary>
    public class NoMessageException : TempMailException
    {
        /// <summary>Creates the exception.</summary>
        public NoMessageException(string message) : base(message) { }
    }

    /// <summary>
    /// The mail arrived but held no verification code, or no clear link to click. Thrown only by
    /// <see cref="TempMailClient.WaitForCodeAsync"/> and <see cref="TempMailClient.WaitForActionUrlAsync"/>,
    /// which have nowhere else to put that answer. The structured helpers return it as data.
    /// </summary>
    public class ExtractionException : TempMailException
    {
        /// <summary>Creates the exception.</summary>
        public ExtractionException(string message, string messageId, string confidence) : base(message)
        {
            MessageId = messageId;
            Confidence = confidence;
        }

        /// <summary>The message that arrived.</summary>
        public string MessageId { get; }

        /// <summary>The extractor's confidence, usually "none".</summary>
        public string Confidence { get; }
    }

    /// <summary>A webhook delivery failed verification. Treat as hostile input.</summary>
    public class InvalidSignatureException : TempMailException
    {
        /// <summary>Creates the exception.</summary>
        public InvalidSignatureException(string message) : base("webhook rejected: " + message) { }
    }
}
