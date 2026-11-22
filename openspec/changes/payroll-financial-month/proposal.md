## Why

The user starts a financial month when its payroll arrives, even if the calendar month has not ended. Calendar-based imports and forecasts can reject or misclassify expenses made after that date.

## What Changes

- Identify the payroll that starts a financial month and offer to close the preceding month after the receipt is recorded, without closing it automatically.
- Assign actual expenses to the financial month determined by the payroll receipt date, including expenses imported after the previous month is closed or in the same batch as the payroll.
- Ask the user to classify expenses on the payroll day when their order relative to the receipt is unknown.
- Show expenses already recorded after the newly identified payroll and request confirmation before moving them to the new financial month.
- Before closing the preceding month, let the user choose which unpaid forecasts to move to the new month.
- Preserve real transaction dates, avoid duplicate movements and forecasts, and keep balances and budgets consistent.
- Preserve existing calendar-based behavior where a payroll boundary is not established.

## Capabilities

### New Capabilities

- `payroll-financial-month`: Payroll-defined financial month boundaries, close confirmation and expense allocation.

### Modified Capabilities

None.

## Impact

- Backend ledger, payroll identification, import review and application, month close, forecasts, balance calculations, persistence and API contracts.
- Frontend import review, payroll confirmation, month close and financial-month presentation.
- Existing user data and unrelated changes remain unchanged; no deployment or production data mutation is included.
