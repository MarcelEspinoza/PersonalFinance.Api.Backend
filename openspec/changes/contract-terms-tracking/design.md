## Context

The app already connects each user's Google account for Calendar and Tasks (`Features/Calendar`): OAuth authorization with a stored, encrypted refresh token (`GoogleCalendarTokenProtector`), a background worker with leases and retries, and connection state in Settings > Google. It also calls Anthropic through `AnthropicMessages` with per-task model routing, has a reminders service with email dispatch (`ReminderEmailDispatcher`), and a dashboard that aggregates notices. There is no notion of a contract or of reading mail today.

## Goals / Non-Goals

**Goals:**
- Keep one durable record per contract with its full version history and original documents.
- Read only labelled Gmail messages, automatically and idempotently.
- Explain every update automatically in plain Spanish, grounded on the stored previous explained version, with an explicit deadline when one exists.
- Surface updates on the dashboard, as reminders and by email, without changing any financial data.

**Non-Goals:**
- Reading, classifying or storing unlabelled mail.
- Sending mail on the user's behalf, replying to companies or cancelling contracts.
- Legal advice; explanations are informative and always link to the original document.
- Automatically changing ledger forecasts when a price changes (the notice suggests it; the user applies it).

## Decisions

1. **Gmail API with `gmail.readonly`, filtered by label** over IMAP or a forwarding address. The Google OAuth setup already exists, the API supports label queries and incremental history, and no inbound mail infrastructure is needed. The label is chosen by the user (default `Contratos`) and created in Gmail by the user through a filter; the app only queries `label:<id>`.
2. **Separate consent, shared Google client.** Gmail is a separate connection (`GmailConnection`) started from the Contracts page with its own PKCE authorization that requests only `gmail.readonly`, so Calendar users are not forced to grant mail access. The token response must include `gmail.readonly` or the connection is rejected. The callback reuses the already registered Google redirect URI: `GoogleCalendarController.Callback` hands the request to `GmailService` when the `state` belongs to a pending Gmail authorization. Tokens are encrypted with the same `GoogleCalendarTokenProtector` under a distinct `gmail` purpose.
3. **Polling the label** over Pub/Sub push and over history IDs. A worker checks every minute which users are due (every 15 minutes per connected user), lists the label with `messages.list` and skips message ids already recorded in `GmailProcessedMessage` (unique per user), so reprocessing is idempotent. Each run processes at most 25 new messages; when more remain the next run continues immediately. A label-scoped history API does not exist and the label is small, so listing it is simpler and as cheap. Push notifications need a public Pub/Sub topic and add operational cost for a single-user app.
4. **Store originals, then explain automatically.** Each message is saved as a `ContractDocument` (sanitised HTML/text plus PDF attachments up to a size limit) before any AI call. A matched or assigned email version is stored as `pending_explanation` and the worker explains it within a minute. A manual upload is stored as `pending_explanation` with a 10-minute lease and explained in the same request, so the user sees the result and the filled key conditions at once. `POST /contracts/versions/{id}/explain` lets the user retry a failed or unexplained version. AI cost stays low because only labelled emails and uploaded documents reach the AI.
5. **Matching before explaining.** The sender domain and AI-extracted company name are matched against existing contracts; ambiguous or unknown senders create a "pending match" item that the user confirms or turns into a new contract.
6. **Explanation contract.** The AI receives the new document and the previous version's text and must return strict JSON: summary, list of changes, effective date, money impact (none / increase / decrease / unknown, with amount if stated), action deadline and the action available. Results are validated; dates and amounts that are not literally present in the document are discarded. Uses a new `AnthropicMessages` task route `Contracts`.
7. **Notices and reminders derive from explanations.** A dashboard endpoint returns unread contract updates ordered by severity and deadline. When an action deadline exists and has not passed, a reminder (source `contract`, notified up to 7 days before) is created once and linked from the version; one email per new labelled email document is sent after its explanation (with the summary and action) or when it needs assignment, through the existing email sender to users with a confirmed email.
8. **Ledger link through a concept.** A contract links optionally to a concept of the chart of accounts. The detail shows the concept's active recurring rule and its next planned or pending entry, so no separate link to a recurring rule is needed.
9. **Explanation fills empty key conditions.** Conditions extracted by the AI are written only into contract fields that are still empty; values entered by the user are never overwritten.

## Risks / Trade-offs

- [`gmail.readonly` is a restricted scope; unverified apps show a warning and, in Testing mode, refresh tokens expire after 7 days] → Run the OAuth app in production mode for personal use (under 100 users), show a clear "reconnect" state as Calendar does, and keep manual upload as a fallback.
- [Privacy of mail content] → Only labelled messages are fetched; originals are stored per user, never sent anywhere except the AI call for explanation, and can be deleted with the contract.
- [AI misreads a change or a deadline] → Strict JSON validation, deadlines only when literally present, link to the original, and the notice states that it is an automatic summary.
- [Large attachments or many messages] → Size limits per attachment, bounded batch per run, and backoff on Gmail quota errors.
- [Duplicate notices for the same update sent twice] → Content hash per document; identical documents for the same contract are stored once and not explained again.

## Migration Plan

Additive EF migration only. Deploy backend first (features hidden until Gmail is connected), then frontend. Rollback: disconnect Gmail and revert the deployment; the new tables can remain unused.

## Open Questions

- Whether the existing Google OAuth client must be switched from Testing to Production to keep long-lived Gmail tokens (to be checked in Google Cloud Console).
