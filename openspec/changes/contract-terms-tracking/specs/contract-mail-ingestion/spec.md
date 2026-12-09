## ADDED Requirements

### Requirement: Read-only Gmail connection
The system SHALL request Gmail access only with the `gmail.readonly` scope, through a separate consent from the Contracts page, and SHALL store the token encrypted like the Calendar token.

#### Scenario: Connect Gmail
- **WHEN** the user connects Gmail and grants access
- **THEN** the connection shows as active with the chosen label

#### Scenario: Calendar user without Gmail consent
- **WHEN** the user has Calendar connected but did not grant Gmail access
- **THEN** mail ingestion stays disabled and Calendar keeps working

### Requirement: Label-scoped ingestion
The system SHALL only read messages that carry the configured label (default `Contratos`) and SHALL never fetch other messages.

#### Scenario: Unlabelled message
- **WHEN** a terms update arrives without the label
- **THEN** the system does not read or store it

#### Scenario: Missing label
- **WHEN** the configured label does not exist in Gmail
- **THEN** the connection shows a warning asking the user to create it

### Requirement: Automatic and idempotent import
A background worker SHALL check for new labelled messages at least every 15 minutes, store each message once, and save its body and PDF attachments within size limits.

#### Scenario: New labelled message
- **WHEN** a new message with the label arrives
- **THEN** within the next run the system stores it as a document

#### Scenario: Message already processed
- **WHEN** the worker sees a message id it already processed
- **THEN** it skips the message

### Requirement: Matching to contracts
The system SHALL match each imported message to a contract by sender domain or company name. When no single match exists, it SHALL create a pending item that the user assigns to an existing contract or turns into a new one.

#### Scenario: Known sender
- **WHEN** a message arrives from a domain listed on one contract
- **THEN** the document becomes a new version of that contract

#### Scenario: Unknown sender
- **WHEN** a message arrives from a domain not linked to any contract
- **THEN** the system shows it as pending match with the suggested company name

### Requirement: Disconnect
The user SHALL be able to disconnect Gmail; the system SHALL revoke the token and stop importing, keeping stored documents.

#### Scenario: Disconnect
- **WHEN** the user disconnects Gmail
- **THEN** no further messages are read and existing contracts remain
