## ADDED Requirements

### Requirement: Contract records
The system SHALL let the user create, edit, list and delete contracts, each with company name, service, sender domains, status (active / ended), start date and optional end date.

#### Scenario: Create a contract manually
- **WHEN** the user creates a contract with company "Vodafone" and service "Fibra y móvil"
- **THEN** the contract appears in the Contracts list as active

#### Scenario: Delete a contract
- **WHEN** the user deletes a contract
- **THEN** the system removes its versions, documents and explanations

### Requirement: Key conditions
Each contract SHALL store key conditions: price and billing frequency, commitment end date, renewal type, cancellation method and notice period. All fields are optional.

#### Scenario: Show key conditions
- **WHEN** the user opens a contract with price 35 € monthly and commitment until 2027-06-30
- **THEN** the detail view shows the price, frequency and commitment end date

### Requirement: Versions and documents
The system SHALL keep the version history of each contract. Each version SHALL have an effective date, its source (email or manual upload) and one or more stored documents that the user can open.

#### Scenario: Manual upload creates a version
- **WHEN** the user uploads a PDF to a contract
- **THEN** the system stores the PDF and creates a new version marked as manual

#### Scenario: Identical document is not duplicated
- **WHEN** a document with the same content hash as an existing document of the same contract is stored
- **THEN** the system does not create a new version

### Requirement: Request a contract copy
The system SHALL let the user request a copy of a contract from the company by opening a pre-filled Gmail draft (subject and body citing the consumer and GDPR access rights) in the connected Gmail account. The system SHALL NOT send the email itself and SHALL NOT require any extra Google permission.

#### Scenario: Open a pre-filled request
- **WHEN** the user presses "Pedir copia del contrato" on a contract
- **THEN** Gmail opens a new draft with the request text, and the user adds the recipient and sends it

#### Scenario: Contract already uploaded
- **WHEN** the contract has a manually uploaded version
- **THEN** the "Pedir copia del contrato" action is hidden

### Requirement: Link to ledger
A contract SHALL optionally link to a ledger concept so the user can see what the contract costs through that concept's recurring rule and next planned charge.

#### Scenario: Linked recurring expense
- **WHEN** a contract is linked to a concept with an active recurring rule of 35 € monthly
- **THEN** the contract detail shows that amount and the next due date
