using System;
using System.Diagnostics;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using static BestTempmail.Tests.MockServer;

namespace BestTempmail.Tests
{
    public class ClientTests : IDisposable
    {
        const string Addr = "nepu+signup@linsal.site";
        const string Key = "test-key-0000";
        const string Summary = "{\"id\":\"m1\",\"from\":\"Shop <no@shop.com>\",\"subject\":\"Your code\","
            + "\"date\":\"2026-12-27T10:00:00.000Z\",\"has_attachments\":false,\"to\":\"" + Addr + "\"}";

        MockServer? _server;
        TempMailClient? _client;

        MockServer Serve(Func<Req, Reply> handler)
        {
            _server?.Dispose();
            _client?.Dispose();
            _server = new MockServer(handler);
            _client = new TempMailClient(new TempMailClientOptions { ApiKey = Key, BaseUrl = _server.Url });
            return _server;
        }

        TempMailClient Client => _client!;

        public void Dispose()
        {
            _client?.Dispose();
            _server?.Dispose();
        }

        static Reply Listing(params string[] msgs) => Json(200, "{\"success\":true,\"address\":\"" + Addr + "\",\"messages\":["
            + string.Join(",", msgs) + "],\"limit\":1,\"offset\":0,\"returned\":" + msgs.Length
            + ",\"has_more\":false,\"scanned\":" + msgs.Length + ",\"scan_limit_reached\":false}");

        static WaitOptions WaitFor(double secs, ListOptions? filter = null) =>
            new WaitOptions { Timeout = TimeSpan.FromSeconds(secs), Filter = filter };

        // ------------------------------------------------------------- inboxes

        [Fact]
        public async Task CreateInboxSendsNoBodyWhenNothingIsRequested()
        {
            var s = Serve(r => Json(201, "{\"address\":\"a@b.site\",\"created_at\":\"2026-12-27 10:00:00\"}"));
            var inbox = await Client.CreateInboxAsync();
            Assert.Equal("a@b.site", inbox.Address);
            Assert.Equal("", s.Requests[0].Body);
        }

        [Fact]
        public async Task CreateInboxSendsOnlyTheFieldsThatWereSet()
        {
            var s = Serve(r => Json(201, "{\"address\":\"a@b.site\"}"));
            await Client.CreateInboxAsync(new CreateInboxOptions { Domain = "linsal.site", LifetimeMinutes = 60 });
            Assert.Equal("{\"domain\":\"linsal.site\",\"lifetime_minutes\":60}", s.Requests[0].Body);
        }

        [Fact]
        public async Task CreateInboxThrowsWhenNoAddressComesBack()
        {
            Serve(r => Json(201, "{}"));
            await Assert.ThrowsAsync<TempMailException>(() => Client.CreateInboxAsync());
        }

        [Fact]
        public async Task CreateInboxesValidatesWithoutCallingTheApi()
        {
            var s = Serve(r => Json(200, "{}"));
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Client.CreateInboxesAsync(0));
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Client.CreateInboxesAsync(51));
            Assert.Empty(s.Requests);
        }

        [Fact]
        public async Task CreateInboxes()
        {
            var s = Serve(r => Json(200, "{\"count\":2,\"quota_charged\":2,\"inboxes\":[{\"address\":\"a@x\"},{\"address\":\"b@x\"}]}"));
            var r = await Client.CreateInboxesAsync(2);
            Assert.Equal(new[] { "a@x", "b@x" }, r.Addresses.ToArray());
            Assert.Equal("/v1/inboxes/bulk", s.Requests[0].Path);
            Assert.Equal("{\"count\":2}", s.Requests[0].Body);
        }

        [Fact]
        public async Task DeleteInboxTreatsMissingAsSuccessAndAcceptsTheLiveShape()
        {
            Serve(r => Json(404, "{\"error\":\"Inbox not found or expired.\"}"));
            await Client.DeleteInboxAsync(Addr);
            Serve(r => Json(200, "{\"success\":true}"));
            await Client.DeleteInboxAsync(Addr);
            Serve(r => Json(500, "{\"error\":\"Server error.\"}"));
            await Assert.ThrowsAsync<ApiException>(() => Client.DeleteInboxAsync(Addr));
        }

        [Fact]
        public async Task TestInboxDeletesOnDisposeEvenWhenTheTestThrows()
        {
            var s = Serve(r => r.Method == "POST" ? Json(201, "{\"address\":\"" + Addr + "\"}") : Json(200, "{\"success\":true}"));
            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            {
                await using var inbox = await Client.CreateTestInboxAsync();
                Assert.Equal(Addr, inbox.Address);
                throw new InvalidOperationException("test failed");
            });
            Assert.Equal("DELETE", s.Requests.Last().Method);
        }

        [Fact]
        public async Task CleanupFailureNeverHidesTheResultAndKeepSkipsIt()
        {
            var s = Serve(r => r.Method == "POST" ? Json(201, "{\"address\":\"" + Addr + "\"}") : Json(500, "{}"));
            await using (var inbox = await Client.CreateTestInboxAsync()) { Assert.Equal(Addr, inbox.Address); }
            var before = s.Requests.Count;
            await using (var kept = (await Client.CreateTestInboxAsync()).Keep()) { }
            Assert.Equal(before + 1, s.Requests.Count); // the create, and no delete
        }

        [Fact]
        public async Task PlusAddressedAddressSurvivesThePath()
        {
            var s = Serve(r => Json(200, "{\"address\":\"" + Addr + "\",\"message_count\":0}"));
            await Client.GetInboxAsync(Addr);
            Assert.Equal("/v1/inboxes/nepu%2Bsignup%40linsal.site", s.Requests[0].Path);
        }

        // ------------------------------------------------------------ messages

        [Fact]
        public async Task ListMessagesSendsEveryFilter()
        {
            var s = Serve(r => Listing());
            await Client.ListMessagesAsync(Addr, new ListOptions
            {
                Limit = 20, Offset = 40, Order = MessageOrder.Oldest,
                From = "github", Subject = "verify", Query = "confirm", To = "+signup", Body = "click",
                ExcludeFrom = "news", ExcludeSubject = "welcome", AttachmentName = "invoice", AttachmentType = "pdf",
                HasAttachments = false, HasCode = true, HasLink = false,
                Since = new DateTimeOffset(2026, 12, 27, 15, 0, 0, TimeSpan.FromHours(5)),
                Until = new DateTimeOffset(2026, 12, 28, 0, 0, 0, TimeSpan.Zero),
            });
            var q = s.Requests[0].Query;
            var expect = new (string, string)[]
            {
                ("limit", "20"), ("offset", "40"), ("order", "oldest"), ("from", "github"), ("subject", "verify"),
                ("q", "confirm"), ("to", "+signup"), ("body", "click"), ("exclude_from", "news"),
                ("exclude_subject", "welcome"), ("attachment_name", "invoice"), ("attachment_type", "pdf"),
                ("has_attachments", "false"), ("has_code", "true"), ("has_link", "false"),
                ("since", "2026-12-27T10:00:00Z"), ("until", "2026-12-28T00:00:00Z"),
            };
            foreach (var (k, v) in expect) Assert.Equal(v, q[k]);
            Assert.Equal(expect.Length, q.Count);
        }

        [Fact]
        public async Task ListMessagesOmitsUnsetAndEmptyFilters()
        {
            var s = Serve(r => Listing());
            await Client.ListMessagesAsync(Addr, new ListOptions { Subject = "", From = null });
            Assert.Empty(s.Requests[0].Query);
        }

        [Fact]
        public async Task ListOptionsAreValidatedBeforeAnyRequest()
        {
            var s = Serve(r => Listing());
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Client.ListMessagesAsync(Addr, new ListOptions { Limit = 0 }));
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Client.ListMessagesAsync(Addr, new ListOptions { Limit = 201 }));
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Client.ListMessagesAsync(Addr, new ListOptions { Offset = 5001 }));
            await Assert.ThrowsAsync<ArgumentException>(() => Client.ListMessagesAsync(Addr, new ListOptions { From = new string('x', 201) }));
            Assert.Empty(s.Requests);
        }

        [Fact]
        public async Task ListMessagesParsesPagingAndScanFields()
        {
            Serve(r => Json(200, "{\"messages\":[" + Summary + "],\"has_more\":true,\"scanned\":250,\"scan_limit_reached\":true}"));
            var list = await Client.ListMessagesAsync(Addr);
            Assert.True(list.HasMore);
            Assert.True(list.ScanLimitReached);
            Assert.Equal(250, list.Scanned);
            Assert.Equal(Addr, list.Messages[0].To);
            Assert.Equal(new DateTimeOffset(2026, 12, 27, 10, 0, 0, TimeSpan.Zero), list.Messages[0].Date);
        }

        [Fact]
        public async Task MessageReadsTheNestedObjectAndTheLiveAttachmentShape()
        {
            var s = Serve(r => Json(200, "{\"success\":true,\"message\":{\"id\":\"m1\",\"subject\":\"x\",\"text\":\"hi\",\"html\":null,"
                + "\"attachments\":[{\"index\":0,\"filename\":\"a.pdf\",\"mime\":\"application/pdf\",\"size\":1234,"
                + "\"downloadable\":false,\"requires_plan\":\"pro\"}]}}"));
            var msg = await Client.GetMessageAsync(Addr, "m1");
            Assert.Equal("/v1/inboxes/nepu%2Bsignup%40linsal.site/messages/m1", s.Requests[0].Path);
            Assert.Equal("hi", msg.Text);
            Assert.Null(msg.Html);
            var a = msg.Attachments[0];
            Assert.Equal(0, a.Index);
            Assert.Equal("a.pdf", a.Filename);
            Assert.Equal("application/pdf", a.Mime);
            Assert.Equal(1234, a.Size);
            Assert.False(a.Downloadable);
            Assert.Equal("pro", a.RequiresPlan);
        }

        [Fact]
        public async Task DownloadAttachmentRefusesWithoutARequestWhenThePlanForbidsIt()
        {
            var s = Serve(r => new Reply(200, "x"));
            var att = new Attachment { Index = 0, Filename = "a.pdf", Downloadable = false, RequiresPlan = "pro" };
            var e = await Assert.ThrowsAsync<TempMailException>(() => Client.DownloadAttachmentAsync(Addr, "m1", att));
            Assert.Contains("a.pdf", e.Message);
            Assert.Contains("pro", e.Message);
            Assert.Empty(s.Requests);
        }

        [Fact]
        public async Task DownloadAttachmentUsesTheServersIndexAndReadsTheFilename()
        {
            var s = Serve(r => new Reply(200, "%PDF-1").With("Content-Type", "application/pdf")
                .With("Content-Disposition", "attachment; filename=\"inv 1+2.pdf\""));
            var att = new Attachment { Index = 3, Filename = "x", Downloadable = true };
            var f = await Client.DownloadAttachmentAsync(Addr, "m1", att);
            Assert.EndsWith("/attachments/3", s.Requests[0].Path);
            Assert.Equal("inv 1+2.pdf", f.Filename);
            Assert.Equal("application/pdf", f.ContentType);
            Assert.Equal("%PDF-1", Encoding.UTF8.GetString(f.Data));
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Client.DownloadAttachmentAsync(Addr, "m1", -1));
        }

        [Fact]
        public async Task OtpAndLinks()
        {
            Serve(r => r.Path.EndsWith("/otp")
                ? Json(200, "{\"message_id\":\"m1\",\"code\":\"482913\",\"confidence\":\"high\",\"candidates\":[{\"code\":\"482913\",\"score\":9}]}")
                : Json(200, "{\"message_id\":\"m1\",\"action_url\":\"https://x.com/v?t=1\",\"confidence\":\"high\",\"links\":["
                    + "{\"url\":\"https://trk.com/c\",\"unwrapped_url\":\"https://x.com/v?t=1\",\"type\":\"action\",\"score\":7.5},"
                    + "{\"url\":\"https://x.com/unsub\",\"type\":\"unsubscribe\",\"unwrapped_url\":null}]}"));
            var otp = await Client.GetOtpAsync(Addr, "m1");
            Assert.Equal("482913", otp.Code);
            Assert.Equal(9, otp.Candidates[0].Score);
            var l = await Client.GetLinksAsync(Addr, "m1");
            Assert.Single(l.ActionLinks);
            Assert.Equal("https://x.com/v?t=1", l.ActionLinks[0].Destination);
            Assert.Equal("https://x.com/unsub", l.All[1].Destination);
        }

        // --------------------------------------------------------------- waits
        //
        // The mock below REFUSES to answer the long poll. A wait that only long-polls cannot pass
        // these tests, which is the bug the GitHub Action shipped with.

        MockServer RefusingWait(params string[] msgs) => Serve(r =>
        {
            if (r.Path.EndsWith("/wait")) return new Reply(500, "this mock refuses the long poll");
            if (r.Path.EndsWith("/otp")) return Json(200, "{\"message_id\":\"m1\",\"code\":\"482913\",\"confidence\":\"high\",\"candidates\":[]}");
            return Listing(msgs);
        });

        [Fact]
        public async Task GuardTheMockReallyRefusesTheLongPoll()
        {
            RefusingWait(Summary);
            await Assert.ThrowsAsync<ApiException>(() => Client.WaitRawAsync(Addr, TimeSpan.FromSeconds(1)));
        }

        [Fact]
        public async Task WaitForMessageFindsMailThatHadAlreadyArrived()
        {
            var s = RefusingWait(Summary);
            Assert.Equal("m1", (await Client.WaitForMessageAsync(Addr, WaitFor(5))).Id);
            Assert.Equal(0, s.Waited);
        }

        [Fact]
        public async Task WaitForCodeFindsMailThatHadAlreadyArrived()
        {
            var s = RefusingWait(Summary);
            Assert.Equal("482913", await Client.WaitForCodeAsync(Addr, WaitFor(5)));
            Assert.Equal(0, s.Waited);
        }

        [Fact]
        public async Task WaitForMessageLongPollsWhenTheInboxIsEmpty()
        {
            var s = Serve(r => r.Path.EndsWith("/wait") ? Json(200, "{\"message\":" + Summary + "}") : Listing());
            Assert.Equal("m1", (await Client.WaitForMessageAsync(Addr, WaitFor(5))).Id);
            Assert.Equal("5", s.Requests.First(r => r.Path.EndsWith("/wait")).Query["timeout"]);
        }

        [Fact]
        public async Task AShort429DuringAWaitPausesAndKeepsWaiting()
        {
            var waits = 0;
            Serve(r =>
            {
                if (!r.Path.EndsWith("/wait")) return Listing();
                if (Interlocked.Increment(ref waits) == 1)
                    return Json(429, "{\"error\":\"Too many concurrent wait requests.\"}").With("Retry-After", "1");
                return Json(200, "{\"message\":" + Summary + "}");
            });
            var clock = Stopwatch.StartNew();
            Assert.Equal("m1", (await Client.WaitForMessageAsync(Addr, WaitFor(10))).Id);
            Assert.True(clock.Elapsed >= TimeSpan.FromMilliseconds(900), "did not pause for Retry-After");
            Assert.Equal(2, waits);
        }

        [Fact]
        public async Task ALong429DuringAWaitIsThrownAtOnce()
        {
            Serve(r => r.Path.EndsWith("/wait")
                ? Json(429, "{\"error\":\"Daily limit reached.\"}").With("Retry-After", "3600")
                : Listing());
            var clock = Stopwatch.StartNew();
            var e = await Assert.ThrowsAsync<ApiException>(() => Client.WaitForMessageAsync(Addr, WaitFor(10)));
            Assert.Equal(429, e.Status);
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2), "should not have waited");
        }

        [Fact]
        public async Task WaitForMessageNeverLongPollsWhenAFilterIsSet()
        {
            var calls = 0;
            var s = Serve(r =>
            {
                if (r.Path.EndsWith("/wait")) return new Reply(500, "no long poll with a filter");
                return Interlocked.Increment(ref calls) >= 2 ? Listing(Summary) : Listing();
            });
            var m = await Client.WaitForMessageAsync(Addr, WaitFor(10, new ListOptions { Subject = "code", HasCode = true }));
            Assert.Equal("m1", m.Id);
            var last = s.Requests.Last();
            Assert.Equal("code", last.Query["subject"]);
            Assert.Equal("true", last.Query["has_code"]);
            Assert.Equal("1", last.Query["limit"]);
            Assert.Equal(0, s.Waited);
        }

        [Fact]
        public async Task WaitRejectsPagingOptionsAndLeavesTheCallersOptionsAlone()
        {
            Serve(r => Listing(Summary));
            await Assert.ThrowsAsync<ArgumentException>(() => Client.WaitForMessageAsync(Addr, WaitFor(1, new ListOptions { Limit = 5 })));
            var mine = new ListOptions { Subject = "x" };
            await Client.WaitForMessageAsync(Addr, WaitFor(2, mine));
            Assert.Null(mine.Limit);
        }

        [Fact]
        public async Task TimeoutIsHonouredAcrossSeveralLongPolls()
        {
            var s = Serve(r => r.Path.EndsWith("/wait") ? Json(200, "{\"message\":null,\"timed_out\":true}") : Listing());
            var clock = Stopwatch.StartNew();
            await Assert.ThrowsAsync<NoMessageException>(() => Client.WaitForMessageAsync(Addr, WaitFor(2.5)));
            Assert.True(clock.Elapsed >= TimeSpan.FromSeconds(2.4));
            Assert.True(s.Waited > 1);
        }

        [Fact]
        public async Task FilteredWaitThrowsNoMessageOnTimeout()
        {
            Serve(r => Listing());
            await Assert.ThrowsAsync<NoMessageException>(() => Client.WaitForMessageAsync(Addr, WaitFor(1, new ListOptions { From = "nobody" })));
        }

        [Fact]
        public async Task CancellationStopsAWait()
        {
            Serve(r => Listing());
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
            var clock = Stopwatch.StartNew();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                Client.WaitForMessageAsync(Addr, WaitFor(30, new ListOptions { From = "nobody" }), cts.Token));
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5));
        }

        [Fact]
        public async Task WaitForCodeThrowsWhenNoCodeCouldBeExtracted()
        {
            Serve(r => r.Path.EndsWith("/otp")
                ? Json(200, "{\"message_id\":\"m1\",\"code\":null,\"confidence\":\"none\",\"candidates\":[]}")
                : Listing(Summary));
            var e = await Assert.ThrowsAsync<ExtractionException>(() => Client.WaitForCodeAsync(Addr, WaitFor(2)));
            Assert.Equal("m1", e.MessageId);
            Assert.Null((await Client.WaitForOtpAsync(Addr, WaitFor(2))).Code);
        }

        [Fact]
        public async Task WaitForActionUrlThrowsWhenNoLinkIsClear()
        {
            Serve(r => r.Path.EndsWith("/links")
                ? Json(200, "{\"message_id\":\"m1\",\"action_url\":null,\"confidence\":\"none\",\"links\":[]}")
                : Listing(Summary));
            await Assert.ThrowsAsync<ExtractionException>(() => Client.WaitForActionUrlAsync(Addr, WaitFor(2)));
        }

        [Fact]
        public async Task RawWaitClampsToTheServerMaximum()
        {
            var s = Serve(r => Json(200, "{\"message\":" + Summary + "}"));
            await Client.WaitRawAsync(Addr, TimeSpan.FromSeconds(500));
            Assert.Equal("55", s.Requests[0].Query["timeout"]);
        }

        // -------------------------------------------------------------- errors

        [Fact]
        public async Task ErrorClassificationAndDetails()
        {
            Serve(r => Json(429, "{\"error\":\"Slow down.\",\"request_id\":\"req_1\",\"upgrade\":\"https://x/pricing\"}").With("Retry-After", "30"));
            var e = await Assert.ThrowsAsync<ApiException>(() => Client.GetUsageAsync());
            Assert.True(e.IsRateLimited);
            Assert.Equal(TimeSpan.FromSeconds(30), e.RetryAfter);
            Assert.Equal("req_1", e.RequestId);
            Assert.Equal("https://x/pricing", e.Upgrade);
            Assert.Contains("429: Slow down.", e.Message);
        }

        [Fact]
        public void EachStatusHelper()
        {
            Assert.True(new ApiException(401, "", null, null, null).IsUnauthorized);
            Assert.True(new ApiException(402, "", null, null, null).IsPaymentRequired);
            Assert.True(new ApiException(404, "", null, null, null).IsNotFound);
            Assert.True(new ApiException(429, "", null, null, null).IsRateLimited);
        }

        [Fact]
        public async Task NonJsonErrorBodyStillProducesAUsefulMessage()
        {
            Serve(r => new Reply(502, "<html>Bad Gateway</html>").With("X-Request-ID", "edge-9"));
            var e = await Assert.ThrowsAsync<ApiException>(() => Client.GetHealthAsync());
            Assert.Contains("Bad Gateway", e.Message);
            Assert.Equal("edge-9", e.RequestId);
        }

        // ------------------------------------------------------------- the key

        [Fact]
        public async Task KeyIsSentAndAKeylessClientSendsNone()
        {
            var s = Serve(r => Json(200, "{\"plan\":\"free\",\"paid\":false,\"key\":{\"x\":1}}"));
            var u = await Client.GetUsageAsync();
            Assert.Equal("free", u.Plan);
            Assert.True(u.Extra!.ContainsKey("key"));
            using (var keyless = new TempMailClient(new TempMailClientOptions { BaseUrl = s.Url })) await keyless.GetUsageAsync();
            Assert.Equal(Key, s.Requests[0].Headers["x-api-key"]);
            Assert.False(s.Requests[1].Headers.ContainsKey("x-api-key"));
            Assert.StartsWith("best-tempmail-dotnet/", s.Requests[0].Headers["User-Agent"]);
        }

        [Fact]
        public void TheKeyNeverReachesToString()
        {
            Serve(r => Json(200, "{}"));
            Assert.DoesNotContain(Key, Client.ToString());
            Assert.DoesNotContain("whsec", new WebhookRegistration { Url = "https://x", Secret = "whsec_123" }.ToString());
        }

        // ---------------------------------------------------------- timestamps

        [Fact]
        public void SpaceTimestampsAreUtc()
        {
            var inbox = JsonSerializer.Deserialize<Inbox>("{\"address\":\"a@b\",\"created_at\":\"2026-11-17 14:03:38\",\"expires_at\":null}")!;
            Assert.Equal(new DateTimeOffset(2026, 11, 17, 14, 3, 38, TimeSpan.Zero), inbox.CreatedAt);
            Assert.Equal(TimeSpan.Zero, inbox.CreatedAt!.Value.Offset);
            Assert.Null(inbox.ExpiresAt);
            Assert.Equal(new DateTimeOffset(2026, 11, 17, 14, 3, 38, TimeSpan.Zero), ApiTimeConverter.Parse("2026-11-17T19:03:38+05:00"));
            Assert.Throws<TempMailException>(() => ApiTimeConverter.Parse("yesterday"));
        }

        // ------------------------------------------------------------ webhooks

        const string Secret = "whsec_test";
        const string Body = "{\"event\":\"message.received\",\"timestamp\":1766829600,\"address\":\"a@b.site\",\"message\":{\"id\":\"m1\",\"subject\":\"Hi\"}}";

        static string Sign(string ts, string body, string secret)
        {
            using var mac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
            return "v1," + Convert.ToBase64String(mac.ComputeHash(Encoding.UTF8.GetBytes(ts + "." + body)));
        }

        static string Now() => DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();

        [Fact]
        public void WebhookAcceptsAGenuineDelivery()
        {
            var ts = Now();
            var e = Webhook.Parse(Secret, ts, Sign(ts, Body, Secret), Encoding.UTF8.GetBytes(Body));
            Assert.Equal("a@b.site", e.Address);
            Assert.Equal("Hi", e.Message.Subject);
        }

        [Fact]
        public void WebhookKnownSignatureComputedByNodeCrypto()
        {
            // crypto.createHmac("sha256", "whsec_test").update("1766829600." + Body).digest("base64"),
            // the library the server signs with.
            var e = Webhook.Parse(Secret, "1766829600", "v1,EQb7/NtzC0YwoxYyuSJqowVb4/YJYDvErWCVykNThJM=",
                Encoding.UTF8.GetBytes(Body), TimeSpan.Zero);
            Assert.Equal(1766829600L, e.Timestamp);
        }

        [Fact]
        public void WebhookRejectsTamperingWrongSecretAndMissingHeaders()
        {
            var ts = Now();
            var sig = Sign(ts, Body, Secret);
            var body = Encoding.UTF8.GetBytes(Body);
            Assert.Throws<InvalidSignatureException>(() => Webhook.Parse(Secret, ts, sig, Encoding.UTF8.GetBytes(Body.Replace("Hi", "Ho"))));
            Assert.Throws<InvalidSignatureException>(() => Webhook.Parse("other", ts, sig, body));
            Assert.Throws<InvalidSignatureException>(() => Webhook.Parse(Secret, "", sig, body));
            Assert.Throws<ArgumentException>(() => Webhook.Parse("", ts, sig, body));
        }

        [Fact]
        public void WebhookRejectsAReplayUnlessTheCheckIsOff()
        {
            var old = (DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 3600).ToString();
            var sig = Sign(old, Body, Secret);
            var body = Encoding.UTF8.GetBytes(Body);
            Assert.Throws<InvalidSignatureException>(() => Webhook.Parse(Secret, old, sig, body));
            Webhook.Parse(Secret, old, sig, body, TimeSpan.Zero);
        }

        [Fact]
        public void WebhookAcceptsABareSignature()
        {
            var ts = Now();
            Webhook.Parse(Secret, ts, Sign(ts, Body, Secret).Replace("v1,", ""), Encoding.UTF8.GetBytes(Body));
        }
    }
}
