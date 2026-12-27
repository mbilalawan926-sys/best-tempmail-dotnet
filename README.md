# best-tempmail for .NET

Disposable email inboxes for automated tests. Create a throwaway address, wait for the
email, and get the verification code or the link to click.

.NET 6 or newer. No dependencies outside .NET itself. Async throughout.

```bash
dotnet add package BestTempmail
```

```csharp
using BestTempmail;

using var client = new TempMailClient(Environment.GetEnvironmentVariable("BTM_API_KEY"));

await using var inbox = await client.CreateTestInboxAsync(); // deleted at the end, even if the test throws

await SignUpAsync(inbox.Address);

var code = await client.WaitForCodeAsync(inbox.Address,
    new WaitOptions { Filter = new ListOptions { Subject = "verify" } });
```

Get a key at [best-tempmail.com/api](https://best-tempmail.com/api). Without one the free tier
applies: 3 inboxes per day per IP, and code and link extraction answer 402.

## These are real addresses on real domains

Most email-testing services are SMTP sandboxes: you point your own application's outgoing mail
at a fake server and read it back. That cannot test a signup on a site you do not control.
best-tempmail receives genuine internet mail at genuine public addresses, so a test can sign up
to a third-party service and get through its email verification. It works the same from
Playwright, Selenium, xUnit, NUnit or MSTest.

## Waiting for mail

```csharp
var opts = new WaitOptions
{
    Timeout = TimeSpan.FromSeconds(90),
    Filter = new ListOptions { From = "github", HasCode = true }, // skips the welcome email
};

MessageSummary msg = await client.WaitForMessageAsync(address, opts);
string code        = await client.WaitForCodeAsync(address, opts);
string url         = await client.WaitForActionUrlAsync(address, opts);
```

Three things these helpers do that a hand-written loop usually gets wrong:

1. **They look at mail that already arrived before waiting.** The long-poll endpoint signals mail
   *arriving* and cannot see a message that landed before the call. In a test the email often
   wins the race against your next line of code. The tests here use a mock that refuses to
   answer the long poll at all, and they fail if this check is removed.
2. **With a filter they poll the listing instead of long-polling**, because the long poll cannot
   filter and a welcome email often arrives a second before the verification email.
3. **The timeout is yours, not the server's.** One long poll is capped at 55 seconds; a
   120-second timeout makes as many requests as it takes and really waits 120 seconds.

`WaitForCodeAsync` throws `ExtractionException` if the mail arrived but held no code, rather
than returning an empty string your test would type into the form. `WaitForOtpAsync` returns the
full result (code, confidence, candidates) as data instead. Every method takes a
`CancellationToken`.

## Searching an inbox

Filters run on the server and combine with AND:

```csharp
var page = await client.ListMessagesAsync(address, new ListOptions
{
    From = "github", Subject = "verify", Query = "confirm your email",
    To = "+signup",                        // plus-addressing: you+signup@...
    Body = "click below",
    ExcludeFrom = "newsletter", ExcludeSubject = "welcome",
    AttachmentName = "invoice", AttachmentType = "pdf",
    HasAttachments = true, HasCode = true, HasLink = true,
    Since = DateTimeOffset.UtcNow.AddHours(-1),
    Order = MessageOrder.Oldest, Limit = 50,
});

if (page.Messages.Count == 0 && page.ScanLimitReached)
{
    // the search stopped looking; narrow it rather than concluding "nothing"
}
```

## Everything else

```csharp
var inbox = await client.CreateInboxAsync(new CreateInboxOptions { Domain = "linsal.site", LifetimeMinutes = 120 });
var batch = await client.CreateInboxesAsync(20);              // paid plans, one per parallel test
await client.GetInboxAsync(address);                           // metadata
await client.DeleteInboxAsync(address);                        // safe to call twice
await client.GetDomainsAsync();

var msg = await client.GetMessageAsync(address, id);           // Text, Html, Attachments
foreach (var att in msg.Attachments)
{
    var file = await client.DownloadAttachmentAsync(address, msg.Id, att); // checks the plan first
    await File.WriteAllBytesAsync(file.Filename ?? "attachment", file.Data);
}

await client.GetOtpAsync(address, id);                         // Code, Confidence, Candidates
(await client.GetLinksAsync(address, id)).ActionLinks;
await client.GetUsageAsync();                                  // plan, hourly quota
```

To send through your own `HttpClient` (a proxy, `IHttpClientFactory`), pass it as the second
constructor argument; it is not disposed by the SDK.

## Webhooks

```csharp
var reg = await client.RegisterWebhookAsync("https://example.com/hooks/tempmail"); // reg.Secret is shown once

// in your endpoint, with the RAW body bytes:
var evt = Webhook.Parse(secret,
    Request.Headers[Webhook.TimestampHeader], Request.Headers[Webhook.SignatureHeader], rawBody);
```

`Parse` throws `InvalidSignatureException` for a bad signature or a delivery older than five
minutes. Without this check anyone who learns the URL could post fake codes to your app.

## Errors

Everything derives from `TempMailException`. `ApiException` carries `Status`, `RequestId`,
`Upgrade` and `RetryAfter`, plus `IsNotFound`, `IsRateLimited`, `IsPaymentRequired` and
`IsUnauthorized`. A wait that times out throws `NoMessageException`.

## Your key stays out of logs

`TempMailClient.ToString()` never shows the key, and a webhook registration's `ToString()` hides
its secret, because test runners print objects when a test fails and CI logs are not private.

## Development

```bash
dotnet test                                            # mocked tests
BTM_API_KEY=... dotnet run --project tests/LiveCheck   # against the real API
```

MIT licensed.
