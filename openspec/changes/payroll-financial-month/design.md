## Context

The ledger stores a calendar period, a planned date and a real settlement date. Imports currently derive unmatched periods from the bank date, and forecasts group entries by planned calendar date. A closed period rejects imports. Payroll can already match a forecast in the following month, but that does not establish a financial-month boundary for other expenses.

## Goals / Non-Goals

**Goals:**

- Persist an unambiguous, user-confirmed payroll boundary for a named financial month.
- Allocate real expenses after that boundary to the correct period regardless of the previous period's closure.
- Ask for individual decisions on expenses dated the same day as payroll when ordering is unknown.
- Offer, but never perform automatically, the close of the preceding month.
- Keep account dates, period totals, variable budgets, forecasts and import deduplication consistent.

**Non-Goals:**

- Automatically connect to a bank, infer an exact intraday order from dates, or automatically close a period.
- Rewrite historical entries without confirmation or treat unrelated income, transfers or extra payments as payroll without confirmation.
- Change payment dates or silently modify existing plans.
- Deploy or mutate production data as part of implementation.

## Decisions

### Persist financial boundaries separately from bank dates

Represent each boundary by its owner, financial month, payroll entry and real receipt date. Use explicit user confirmation or configuration to identify payroll rather than matching an income category name or an amount alone. Validate uniqueness and chronological consistency. Keep the actual date on each transaction and a separate financial-period assignment; never invent a different transaction date to force monthly reporting.

### Resolve imports before applying the batch

Resolve payroll and period assignments for the complete batch, independently of row order, including payroll already recorded or present in that batch. Before committing, require a decision for each expense on an ambiguous payroll day. When the source order can support a suggestion, show it as a suggestion, never as an established fact or automatic decision. Persist user decisions with the reviewed batch, revalidate them on application, and retain the existing fingerprint and forecast matching safeguards. Handle split rows, fees and linked plans consistently; report a conflict rather than silently changing a closed plan or losing its relationship.

### Use the financial period consistently

Financial-period totals and variable spending use the assigned period rather than assuming the real or planned date determines the month. Balance calculations continue to use real transaction dates. Update forecast, outlook, summaries and dependent queries together so an expense is counted once in the correct budget and never counted again in carry-over.

### Keep the close optional and transparent

After confirming a payroll boundary, offer the existing close flow for the preceding period and show outstanding items and the consequences of closing. Declining leaves it open and does not undo the financial boundary. The import review must still direct after-boundary expenses to the new period when the previous period was already closed. An expense before the boundary is not silently shifted merely because its calendar month is closed.

Before closure, show unpaid forecasts and let the user select which ones to move to the new month. Preserve recurring-rule occurrences and linked records, and show conflicts instead of silently duplicating or modifying them. Forecasts not selected remain in the preceding month.

### Review expenses already recorded

When payroll is identified after expenses from the new financial month were already recorded, show the affected expenses and request confirmation before moving them. Require individual decisions for expenses on payroll day. Preserve linked records and closed-period invariants; report conflicts that cannot safely be moved instead of silently rewriting them.

### Keep existing behavior in the absence of an established boundary

Calendar periods remain the fallback for records with no confirmed boundary. Reopening or correcting payroll must not silently invalidate assigned expenses or recalculate closed balances; detect conflicts and request an explicit resolution.

### Store the financial month without losing the real date

An entry assigned to a financial month receives that month's `PeriodId` and a `DueDate` clamped inside that month, while `ValueDate` keeps the real bank date. Monthly summaries group by `PeriodId`, budget and forecast calculators read `DueDate`, and the month-start balance adjustment keeps account balances consistent, so no calculator needs a separate code path. A confirmed payroll entry cannot be edited, unconfirmed or deleted while it defines a boundary; the mark must be removed first.

## Risks / Trade-offs

- Incorrect payroll recognition or an extra payment could move an entire budget: require explicit identification and confirmation.
- Historical imports, same-day ordering, closed forecasts and linked debts can conflict: show the issue and require a decision rather than guessing.
- Split allocations, transfers and fees can double count or lose links: preserve transaction identity and make each path use the same validated resolution.
- Existing forecast queries rely on calendar dates: updating only the import path would produce misleading balances, so dependent projections must be checked together.
- Closing with unconfirmed previous-month expenses can leave them outstanding: show the items before the user's decision and preserve them without silently moving them.

## Migration Plan

Add backward-compatible persistence with no automatic historical reallocation. Deploy backend changes before the frontend that uses the new API; retain calendar behavior until the user establishes a boundary. Rollback must not discard newly recorded boundary decisions or silently reinterpret assigned transactions; disable the new workflow and retain data until a safe migration is agreed.

## Open Questions

- Determine the exact UI and persistence integration for identifying the payroll and reporting conflicting linked forecasts during implementation; never infer or override a user decision.
