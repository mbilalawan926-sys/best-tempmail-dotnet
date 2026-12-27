# Changelog

## 1.0.1 (28 Dec 2026)

- **A short `429` during a wait no longer fails it.** When several tests or jobs wait on one key at once, the API can answer "too many concurrent wait requests" with a `Retry-After` of a few seconds. The wait now pauses for that long (5 seconds if none is given) and keeps waiting within its timeout. A `Retry-After` over 30 seconds is a real limit, such as the free tier's daily cap, and still fails at once.

## 1.0.0 (2026-12-27)

First release. .NET 6 or newer, no dependencies.

- Inboxes: create, bulk create (up to 50), read, delete (idempotent), and `CreateTestInboxAsync()`,
  which deletes the inbox at the end of an `await using` block, even if the test threw.
- Messages: list with every server-side filter (`From`, `Subject`, `Query`, `To`, `Body`, `ExcludeFrom`,
  `ExcludeSubject`, `AttachmentName`, `AttachmentType`, `HasAttachments`, `HasCode`, `HasLink`,
  `Since`, `Until`, `Order`), read one, download attachments.
- Waiting: `WaitForMessageAsync`, `WaitForCodeAsync`, `WaitForOtpAsync`, `WaitForActionUrlAsync`,
  `WaitForLinksAsync`. Looks at mail that already arrived before long-polling, polls the listing when a
  filter is set, and honours the full timeout across as many requests as it takes.
- Code and link extraction, usage, webhooks with signature verification.
