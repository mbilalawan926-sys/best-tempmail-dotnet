// Checks this SDK against the real API. One line per check; keeps going after a failure so one
// break cannot hide the rest. Exits 1 if anything failed.
//
//   BTM_API_KEY=... dotnet run --project tests/LiveCheck
//
// What it cannot cover: nothing here sends an email to the inbox, so code and link extraction on
// real mail are covered by the mocked tests only.
using System;
using System.Diagnostics;
using System.Threading.Tasks;
using BestTempmail;

var key = Environment.GetEnvironmentVariable("BTM_API_KEY");
if (string.IsNullOrEmpty(key))
{
    Console.Error.WriteLine("BTM_API_KEY is not set; refusing to run a live check that would test nothing.");
    return 1;
}

using var client = new TempMailClient(key);
var failures = 0;

async Task Check(string name, Func<Task<string?>> body)
{
    try
    {
        var d = await body();
        Console.WriteLine("PASS  " + name + (string.IsNullOrEmpty(d) ? "" : "  (" + d + ")"));
    }
    catch (Exception e)
    {
        failures++;
        Console.WriteLine($"FAIL  {name}: {e.GetType().Name}: {e.Message}");
    }
}

void Must(bool ok, string why)
{
    if (!ok) throw new Exception(why);
}

await Check("health", async () => { await client.GetHealthAsync(); return null; });
await Check("usage with a key", async () => "plan " + (await client.GetUsageAsync()).Plan);
await Check("the key is not in ToString", () => { Must(!client.ToString().Contains(key), "key leaked"); return Task.FromResult<string?>(null); });

Inbox inbox;
try
{
    inbox = await client.CreateInboxAsync();
}
catch (Exception e)
{
    Console.WriteLine("FAIL  create inbox: " + e.Message);
    return 1;
}
var a = inbox.Address;
await Check("create inbox", () =>
{
    Must(inbox.ExpiresAt == null || inbox.ExpiresAt > DateTimeOffset.UtcNow, "expiry is in the past: UTC parsing is wrong");
    return Task.FromResult<string?>(a);
});
await Check("domains", async () => { Must((await client.GetDomainsAsync()).Count > 0, "empty"); return null; });
await Check("inbox info", async () => { Must((await client.GetInboxAsync(a)).Address == a, "mismatch"); return null; });
await Check("empty listing", async () => { Must((await client.ListMessagesAsync(a)).Messages.Count == 0, "not empty"); return null; });
await Check("every search filter is accepted", async () =>
{
    await client.ListMessagesAsync(a, new ListOptions
    {
        From = "a", Subject = "b", Query = "c", To = "+x", Body = "d", ExcludeFrom = "e", ExcludeSubject = "f",
        AttachmentName = "g", AttachmentType = "pdf", HasAttachments = false, HasCode = true, HasLink = false,
        Since = DateTimeOffset.UtcNow.AddHours(-1), Order = MessageOrder.Oldest, Limit = 5,
    });
    return null;
});
await Check("filtered wait times out cleanly", async () =>
{
    try
    {
        await client.WaitForMessageAsync(a, new WaitOptions { Timeout = TimeSpan.FromSeconds(3), Filter = new ListOptions { Subject = "never" } });
        throw new Exception("returned a message");
    }
    catch (NoMessageException)
    {
        return null;
    }
});
await Check("unfiltered wait honours a timeout above 55s", async () =>
{
    var clock = Stopwatch.StartNew();
    try
    {
        await client.WaitForMessageAsync(a, new WaitOptions { Timeout = TimeSpan.FromSeconds(70) });
        throw new Exception("returned a message");
    }
    catch (NoMessageException)
    {
        var w = clock.Elapsed.TotalSeconds;
        Must(w >= 69, $"gave up after {w:0.0}s");
        return $"waited {w:0.0}s across multiple long polls, then reported nothing";
    }
});
await Check("unknown message is a 404", async () =>
{
    try
    {
        await client.GetMessageAsync(a, "nope");
        throw new Exception("no error");
    }
    catch (ApiException e)
    {
        Must(e.IsNotFound, "got " + e.Status);
        return null;
    }
});
await Check("delete inbox", async () => { await client.DeleteInboxAsync(a); return null; });
await Check("delete again is not an error", async () => { await client.DeleteInboxAsync(a); return null; });

Console.WriteLine(failures == 0 ? "\nALL PASSED" : $"\n{failures} FAILED");
return failures == 0 ? 0 : 1;
