## ADDED Requirements

### Requirement: Automatic explanation
The system SHALL explain every contract version automatically: an uploaded document in the same upload request, and a labelled email as soon as it is stored for a contract or assigned to one. The user SHALL be able to ask again with "Explícamelo" for a version that failed or was never explained.

#### Scenario: Contract uploaded
- **WHEN** the user uploads a contract document
- **THEN** the upload returns with the explanation and fills the empty key conditions of the contract

#### Scenario: Labelled email arrives
- **WHEN** a labelled email is stored for a contract
- **THEN** the system explains it in the background without any user action

#### Scenario: User asks again
- **WHEN** the user presses "Explícamelo" on a failed or unexplained version
- **THEN** the system explains it immediately and shows the result

### Requirement: Plain-language explanation
For each contract version, the system SHALL generate, in Spanish, a short summary of what the document is, the list of changes against the previous version, the effective date, the money impact (none / increase / decrease / unknown, with amount when stated) and the action available with its deadline.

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
The dashboard SHALL show unread contract updates, ordered by money impact first and then by deadline, until the user marks them as read. Unexplained documents SHALL offer the "Explícamelo" action.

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
The system SHALL send the user one email per new labelled email document, with a link to the Contracts page. When the document was explained, the email SHALL include the summary and the available action with its deadline; when it needs assignment, the email SHALL ask the user to assign it.

#### Scenario: Summary sent once
- **WHEN** a labelled email for a contract is explained
- **THEN** one email with the summary and the action is sent for that document

#### Scenario: Unassigned email
- **WHEN** a labelled email cannot be matched to a contract
- **THEN** one email asks the user to assign it in the app
