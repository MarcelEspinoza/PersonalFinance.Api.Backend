## ADDED Requirements

### Requirement: Confirmed payroll defines a financial month
The system SHALL allow a user to identify and confirm a payroll receipt as the start of its financial month, storing its real receipt date and financial-month assignment. Unrelated or ambiguous income SHALL NOT silently establish a boundary.

#### Scenario: Payroll arrives before its financial month
- **WHEN** the user confirms the December payroll received on November 27
- **THEN** the system records November 27 as the start of the December financial month without changing the payroll's real date

#### Scenario: An income is not identified as payroll
- **WHEN** another income is recorded
- **THEN** it does not automatically establish a payroll boundary

### Requirement: Offer to close the preceding month
After a payroll boundary is confirmed, the system SHALL offer to close the preceding month, show relevant outstanding items and close it only after explicit user confirmation. Declining SHALL leave the month open without removing the boundary.

#### Scenario: The user declines closure
- **WHEN** the user declines to close November after confirming December payroll
- **THEN** November stays open and expenses after the boundary still belong to December

#### Scenario: The preceding month has unpaid forecasts
- **WHEN** the user reviews November before closing it
- **THEN** the system shows unpaid forecasts and allows the user to select which ones to move to December
- **AND** forecasts not selected remain in November
- **AND** the system preserves recurring and linked-record integrity or reports an actionable conflict

### Requirement: Assign expenses by financial boundary
The system SHALL assign actual expenses after a confirmed payroll boundary to its financial month, preserving their real dates and accounting for them in that month's budget, summaries and forecasts.

#### Scenario: Expense is imported after the previous month was closed
- **WHEN** an expense dated November 28 is imported after the confirmed November 27 December-payroll boundary and November is closed
- **THEN** the expense is recorded once in December with its real November 28 date

#### Scenario: Payroll and expenses share an import
- **WHEN** an import contains a confirmed December payroll dated November 27 and an expense dated November 28, in any row order
- **THEN** the expense is assigned to December even if November remains open

#### Scenario: Expense precedes the boundary
- **WHEN** an expense predates the confirmed payroll boundary and its assigned period is closed
- **THEN** the system reports the conflict instead of silently moving it to the next period

#### Scenario: An expense was recorded before payroll was identified
- **WHEN** an existing expense is dated after a newly identified payroll and is assigned to the preceding period
- **THEN** the system shows the expense and requests confirmation before moving it to the new financial month
- **AND** it reports any closed-period or linked-record conflict rather than silently changing the existing entry

### Requirement: Resolve ambiguous same-day expenses
When a transaction has the payroll date but its order relative to payroll cannot be established, the system SHALL ask the user whether each expense occurred before or after payroll and SHALL persist and honor the choice.

#### Scenario: Expenses on payroll day
- **WHEN** an import contains expenses dated November 27 and does not establish their order relative to payroll
- **THEN** the user can classify each expense before application and after-payroll expenses are assigned to December
- **AND** any suggestion based on source row position is clearly labeled and requires confirmation

### Requirement: Protect balances and existing links
The system SHALL preserve actual bank dates and duplicate detection, count each expense once, and prevent silent changes to closed forecasts or linked records. Incompatible links SHALL produce an actionable conflict.

#### Scenario: Imported expense is linked to a closed forecast
- **WHEN** an expense after the boundary is linked to a forecast in the closed preceding period
- **THEN** the system does not silently alter the closed forecast and asks the user to resolve the conflict

#### Scenario: No confirmed boundary exists
- **WHEN** a transaction has no applicable confirmed payroll boundary
- **THEN** existing calendar-based behavior remains in effect
