## Why

Companies regularly email updates to their terms and conditions, and they are easy to ignore even though they can raise prices, add fees or open a short window to cancel without penalty. The user wants every contract stored in the app and each update explained automatically in plain language, with a clear deadline when action is possible.

## What Changes

- Add a **Contracts** section: one record per company/service with its current terms version, key conditions (price, commitment period, renewal, cancellation method and notice), stored documents (PDF or email body) and an optional link to the ledger concept it charges to.
- Connect Gmail with **read-only** access limited to messages carrying a user-chosen label (default `Contratos`); the app never reads other mail.
- Detect new labelled messages automatically, store the original message, and match it to an existing contract or propose a new one.
- Use the existing Anthropic integration, only when the user asks for it, to explain an update: what the document is, what changed against the previous stored version, effective date, financial impact and the deadline to object or cancel for free.
- Show pending updates as a dashboard notice with two severities: affects money / informational only.
- Create a reminder with the objection/cancellation deadline when the update allows one.
- Send an email notice when a new labelled document arrives, through the existing email sender.
- Allow manual upload of a document as a fallback and to register contracts that never arrived by email.

## Capabilities

### New Capabilities

- `contracts`: Storing contracts, their versions, documents and key conditions, and linking them to ledger concepts.
- `contract-mail-ingestion`: Read-only, label-scoped Gmail connection that imports labelled messages and matches them to contracts.
- `contract-update-explanations`: AI explanation of each update and the resulting dashboard notice, deadline reminder and email summary.

### Modified Capabilities

None.

## Impact

New entities and EF migration (contracts, versions, documents, mail connection state, processed messages), a Gmail HTTP client and background worker, new API controllers, a dashboard notice endpoint, reuse of the Google OAuth credentials and token encryption already used by Google Calendar (adding the `gmail.readonly` scope through a separate consent), reuse of `AnthropicMessages`, the reminders service and the email sender. Frontend: new Contracts page (including the Gmail connection and label settings) and a dashboard notice card. Requires no new secrets beyond the existing Google and Anthropic configuration.
