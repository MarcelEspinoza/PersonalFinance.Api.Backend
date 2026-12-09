## ADDED Requirements

### Requirement: On-demand explanation
New contract versions SHALL be stored without calling the AI. The system SHALL explain a version only when the user asks for it, so AI cost is incurred only for the documents the user wants explained.

#### Scenario: New document arrives
- **WHEN** a labelled email or an uploaded document is stored for a contract
- **THEN** the version is shown as stored and not explained, with an "Explícamelo" action, and no AI call is made

#### Scenario: User asks for an explanation
- **WHEN** the user presses "Explícamelo" on a stored or failed version
- **THEN** the system explains it immediately and shows the result

### Requirement: Plain-language explanation
For each contract version the user asks to explain, the system SHALL generate, in Spanish, a short summary of what the document is, the list of changes against the previous version, the effective date, the money impact (none / increase / decrease / unknown, with amount when stated) and the action available with its deadline.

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
- **THEN** the version is kept with status "pending explanation" and retried automatically a limited number of times

### Requirement: Dashboard notice
The dashboard SHALL show unread contract updates, both new unexplained documents and explained updates, ordered by money impact first and then by deadline, until the user marks them as read. Unexplained documents SHALL offer the "Explícamelo" action.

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

### Requirement: Email notice
The system SHALL send the user one email when a new labelled email document is stored or needs assignment, with a link to the Contracts page. The email SHALL NOT include an AI explanation.

#### Scenario: Notice sent once
- **WHEN** a new labelled email is stored for a contract
- **THEN** one email tells the user a new document arrived and can be explained in the app
