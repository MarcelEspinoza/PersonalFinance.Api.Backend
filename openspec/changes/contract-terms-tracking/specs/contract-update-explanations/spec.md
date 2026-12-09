## ADDED Requirements

### Requirement: Plain-language explanation
For each new contract version the system SHALL generate, in Spanish, a short summary of what the document is, the list of changes against the previous version, the effective date, the money impact (none / increase / decrease / unknown, with amount when stated) and the action available with its deadline.

#### Scenario: Price increase
- **WHEN** a version states the monthly price rises from 35 € to 38 € on 2027-02-01
- **THEN** the explanation reports an increase of 3 € per month effective 2027-02-01

#### Scenario: First version
- **WHEN** a contract has no previous version
- **THEN** the explanation summarises the key conditions instead of a list of changes

### Requirement: Grounded output
The system SHALL only keep dates and amounts that appear literally in the document, SHALL link the explanation to the original document and SHALL mark it as an automatic summary.

#### Scenario: Deadline not in document
- **WHEN** the AI returns a deadline that does not appear in the document text
- **THEN** the system discards that deadline

#### Scenario: AI failure
- **WHEN** the AI call fails or returns invalid output
- **THEN** the version is kept with status "pending explanation" and retried later

### Requirement: Dashboard notice
The dashboard SHALL show unread contract updates, ordered by money impact first and then by deadline, until the user marks them as read.

#### Scenario: Unread update
- **WHEN** an explained update is unread
- **THEN** the dashboard shows the company, a one-line summary, the impact and the deadline

#### Scenario: Mark as read
- **WHEN** the user marks the update as read
- **THEN** it disappears from the dashboard and remains in the contract history

### Requirement: Deadline reminder
When an explanation has an action deadline, the system SHALL create one reminder for that date describing the action.

#### Scenario: Cancellation window
- **WHEN** an update allows free cancellation until 2027-01-31
- **THEN** a reminder exists for 2027-01-31 and is not duplicated on reprocessing

### Requirement: Email summary
The system SHALL send the user an email with the explanation and a link to the contract when an update is explained.

#### Scenario: Summary sent once
- **WHEN** an update is explained
- **THEN** one summary email is sent for that update
