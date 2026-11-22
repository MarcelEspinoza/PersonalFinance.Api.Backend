## 1. Financial boundaries

- [x] 1.1 Add backward-compatible persistence and validation for user-confirmed payroll boundaries and individual same-day decisions.
- [ ] 1.2 Implement explicit payroll identification and boundary confirmation for imported and manually confirmed income.
- [ ] 1.3 Handle boundary edits, reopening and conflicts without silently modifying closed periods or previously allocated entries.

## 2. Ledger and import allocation

- [ ] 2.1 Resolve the entire import batch against confirmed and in-batch payroll boundaries, independently of row order.
- [ ] 2.2 Require and persist individual before/after decisions for expenses on payroll day.
- [ ] 2.3 Allocate paid expenses, split rows, fees and manual entries to their financial period while preserving real dates, deduplication and links.
- [ ] 2.4 Surface actionable conflicts for closed forecasts and incompatible linked entries.
- [ ] 2.5 Review previously recorded expenses affected by a new payroll boundary and move only those explicitly confirmed, preserving links and closed-period invariants.

## 3. Balances and presentation

- [ ] 3.1 Update financial-period summaries, variable budgets, forecasts and outlook calculations without double-counting account balances or carry-over.
- [ ] 3.2 Offer an explicit previous-month close after payroll confirmation, displaying pending items and preserving the boundary when declined.
- [ ] 3.3 Allow the user to select unpaid forecasts to move before closing, without duplicating recurring forecasts or damaging links.
- [ ] 3.4 Add import review and payroll confirmation UI for boundary and same-day decisions.

## 4. Verification

- [ ] 4.1 Run the applicable backend and frontend builds and existing non-test checks; do not write or run tests for this project.
- [ ] 4.2 Review the implementation against the scenarios, preserving unrelated changes and documenting actual validation.
- [ ] 4.3 [MANUAL] Validation recorded in VALIDATION.md and countersigned by the change owner.
