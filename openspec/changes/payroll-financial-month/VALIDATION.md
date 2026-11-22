# Validation — payroll-financial-month

## Automated checks run

- Backend: `dotnet build PersonalFinance.Api.csproj` — 0 errors.
- Backend test project compiled only (`dotnet build tests\PersonalFinance.Api.Tests`); tests are not run for this project by owner decision.
- Frontend: `npm run build` succeeds; ESLint clean on all changed files. `npm run typecheck` reports only pre-existing errors in untouched files (`TransactionModal.tsx`, `components/ui/*`).

## Not yet validated

- No functional preview was run (no local database/Docker available).

## Manual checks for the owner

- [ ] Import a statement containing the payroll: mark it as the payroll of the next month, apply, and confirm later expenses count in that month.
- [ ] An expense on payroll day asks "Antes/Después" and lands in the chosen month.
- [ ] After marking, the review dialog lists earlier-recorded expenses and pending forecasts; only the selected ones move.
- [ ] Optional close of the previous month from the review dialog works and can be declined.
- [ ] Marking/unmarking the payroll from the monthly ledger works; the marked entry cannot be edited until unmarked.
- [ ] Importing into a closed month uses the payroll month instead of failing.

## Sign-off

- Change owner: ____________________  Date: __________
