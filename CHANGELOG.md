# Changelog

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
