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

### Requirement: Link to ledger
A contract SHALL optionally link to a ledger concept so the user can see what the contract costs through that concept's recurring rule and next planned charge.

#### Scenario: Linked recurring expense
- **WHEN** a contract is linked to a concept with an active recurring rule of 35 € monthly
- **THEN** the contract detail shows that amount and the next due date
