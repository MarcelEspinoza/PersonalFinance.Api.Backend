## 1. Financial boundaries

- [x] 1.1 Add backward-compatible persistence and validation for user-confirmed payroll boundaries and individual same-day decisions.
- [x] 1.2 Implement explicit payroll identification and boundary confirmation for imported and manually confirmed income.
- [x] 1.3 Handle boundary edits, reopening and conflicts without silently modifying closed periods or previously allocated entries.

## 2. Ledger and import allocation

- [x] 2.1 Resolve the entire import batch against confirmed and in-batch payroll boundaries, independently of row order.
- [x] 2.2 Require and persist individual before/after decisions for expenses on payroll day.
- [x] 2.3 Allocate paid expenses, split rows, fees and manual entries to their financial period while preserving real dates, deduplication and links.
- [x] 2.4 Surface actionable conflicts for closed forecasts and incompatible linked entries.
- [x] 2.5 Review previously recorded expenses affected by a new payroll boundary and move only those explicitly confirmed, preserving links and closed-period invariants.

## 3. Balances and presentation

- [x] 3.1 Update financial-period summaries, variable budgets, forecasts and outlook calculations without double-counting account balances or carry-over.
- [x] 3.2 Offer an explicit previous-month close after payroll confirmation, displaying pending items and preserving the boundary when declined.
- [x] 3.3 Allow the user to select unpaid forecasts to move before closing, without duplicating recurring forecasts or damaging links.
- [x] 3.4 Add import review and payroll confirmation UI for boundary and same-day decisions.

## 4. Verification

- [x] 4.1 Run the applicable backend and frontend builds and existing non-test checks; do not write or run tests for this project.
- [x] 4.2 Review the implementation against the scenarios, preserving unrelated changes and documenting actual validation.
- [ ] 4.3 [MANUAL] Validation recorded in VALIDATION.md and countersigned by the change owner.
