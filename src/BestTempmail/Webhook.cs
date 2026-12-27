using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace BestTempmail
{
    /// <summary>
    /// Verifies and decodes webhook deliveries. Without this check anyone who learns your webhook
    /// URL could feed your application verification codes of their choosing.
    /// <code>
    /// var evt = Webhook.Parse(secret,
    ///     Request.Headers[Webhook.TimestampHeader], Request.Headers[Webhook.SignatureHeader], rawBodyBytes);
    /// </code>
    /// </summary>
    public static class Webhook
    {
        /// <summary>The signature header.</summary>
        public const string SignatureHeader = "X-BTM-Signature";

        /// <summary>The timestamp header.</summary>
        public const string TimestampHeader = "X-BTM-Timestamp";

        /// <summary>How far a delivery's timestamp may be from now before it is a replay.</summary>
        public static readonly TimeSpan DefaultTolerance = TimeSpan.FromMinutes(5);

        /// <summary>
        /// Verifies a delivery and decodes it. <paramref name="body"/> MUST be the raw bytes as
        /// received: re-serialising parsed JSON changes the bytes and the signature will never match.
        /// <paramref name="tolerance"/> defaults to five minutes; <see cref="TimeSpan.Zero"/> skips the
        /// timestamp check, which belongs in a replay test, never in production.
        /// </summary>
        public static WebhookEvent Parse(string secret, string? timestamp, string? signature, byte[] body, TimeSpan? tolerance = null)
        {
            if (string.IsNullOrEmpty(secret)) throw new ArgumentException("a signing secret is required to verify a webhook", nameof(secret));
            if (body == null) throw new ArgumentNullException(nameof(body));
            if (string.IsNullOrEmpty(timestamp) || string.IsNullOrEmpty(signature))
                throw new InvalidSignatureException($"missing {TimestampHeader} or {SignatureHeader}");

            // "v1,<base64>"; a bare value is accepted too.
            var comma = signature!.IndexOf(',');
            var provided = (comma >= 0 ? signature.Substring(comma + 1) : signature).Trim();

            var prefix = Encoding.UTF8.GetBytes(timestamp + ".");
            var signed = new byte[prefix.Length + body.Length];
            Buffer.BlockCopy(prefix, 0, signed, 0, prefix.Length);
            Buffer.BlockCopy(body, 0, signed, prefix.Length, body.Length);
            string expected;
            using (var mac = new HMACSHA256(Encoding.UTF8.GetBytes(secret)))
            {
                expected = Convert.ToBase64String(mac.ComputeHash(signed));
            }

            // Constant time, so the time taken to reject cannot reveal how much of a guessed
            // signature was right.
            if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(provided)))
                throw new InvalidSignatureException("signature does not match");

            var tol = tolerance ?? DefaultTolerance;
            if (tol > TimeSpan.Zero)
            {
                if (!long.TryParse(timestamp, NumberStyles.None, CultureInfo.InvariantCulture, out var secs))
                    throw new InvalidSignatureException($"timestamp \"{timestamp}\" is not a unix time");
                var age = Math.Abs(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - secs);
                if (age > tol.TotalSeconds)
                    throw new InvalidSignatureException($"timestamp is {age}s away from now, outside the {tol.TotalSeconds:0}s tolerance");
            }

            try
            {
                return JsonSerializer.Deserialize<WebhookEvent>(body) ?? throw new TempMailException("webhook payload was empty");
            }
            catch (JsonException e)
            {
                throw new TempMailException("webhook signature verified but the payload would not decode: " + e.Message);
            }
        }
    }

    /// <summary>
    /// An inbox that deletes itself when disposed:
    /// <code>
    /// await using var inbox = await client.CreateTestInboxAsync();
    /// </code>
    /// A failure to tidy up is ignored, so it can never hide the test's own result.
    /// </summary>
    public sealed class TestInbox : IAsyncDisposable, IDisposable
    {
        private readonly TempMailClient _client;
        private bool _keep;
        private bool _done;

        internal TestInbox(TempMailClient client, Inbox inbox)
        {
            _client = client;
            Inbox = inbox;
        }

        /// <summary>The inbox.</summary>
        public Inbox Inbox { get; }

        /// <summary>The address.</summary>
        public string Address => Inbox.Address;

        /// <summary>Keeps the inbox after disposal, to inspect what arrived.</summary>
        public TestInbox Keep()
        {
            _keep = true;
            return this;
        }

        /// <inheritdoc/>
        public async ValueTask DisposeAsync()
        {
            if (_keep || _done) return;
            _done = true;
            try
            {
                await _client.DeleteInboxAsync(Address).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // cleanup must never turn a passing test red
            }
        }

        /// <inheritdoc/>
        public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

        /// <inheritdoc/>
        public override string ToString() => $"TestInbox({Address})";
    }
}
