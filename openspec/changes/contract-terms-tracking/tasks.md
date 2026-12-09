## 1. Data model

- [x] 1.1 Add entities Contract, ContractVersion (with its explanation fields), ContractDocument, GmailConnection, GmailAuthorization and GmailProcessedMessage with per-user ownership
- [x] 1.2 Add unique indexes (user + Gmail message id) and content hashes, and the EF migration

## 2. Contracts API

- [x] 2.1 Implement ContractService and controller: CRUD, key conditions, link to a ledger concept
- [x] 2.2 Add manual document upload and download with size and type limits
- [x] 2.3 Add pending-match endpoints: assign to contract, create contract or dismiss

## 3. Gmail ingestion

- [x] 3.1 Add the separate Gmail consent for `gmail.readonly` with PKCE, verify the granted scope and reuse the token protector with a `gmail` purpose
- [x] 3.2 Implement the Gmail client: resolve label, list messages by label, fetch message and PDF attachments
- [x] 3.3 Implement the ingestion worker with batching, leases, backoff and idempotency
- [x] 3.4 Implement sender/company matching into versions or pending items
- [x] 3.5 Add connection status, label setting, sync now and disconnect endpoints

## 4. Explanations

- [x] 4.1 Add the `Contracts` Anthropic task route and the strict JSON explanation prompt
- [x] 4.2 Validate output (literal dates/amounts), persist explanation, retry pending ones
- [x] 4.3 Create the deadline reminder once per explanation
- [x] 4.4 Send one email per new labelled email document, with the summary once explained
- [x] 4.6 Explain uploads in the upload request and emails in the background, with an `explain` endpoint to retry
- [x] 4.5 Add the dashboard notices endpoint and mark-as-read

## 5. Frontend

- [x] 5.1 Add the Contracts page (list, detail, versions, documents, explanations, upload)
- [x] 5.2 Add the pending-match view
- [x] 5.3 Add Gmail connection and label settings on the Contracts page
- [x] 5.4 Add the contract updates notice card to the dashboard
- [x] 5.5 Add the "Pedir copia del contrato" action that opens a pre-filled Gmail draft

## 6. Verification

- [x] 6.1 Build backend and frontend
- [ ] 6.2 Check Google OAuth client publishing status and test the flow end to end with a labelled message