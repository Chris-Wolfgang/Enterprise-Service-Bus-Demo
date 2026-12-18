type: internal

`MonitorService` has one account snapshot, `GetAccounts()`, which now returns every known account (requests tracked by correlation id, accounts tracked by customer number, and existing accounts) merged by customer number; `GetKnownAccounts()` is gone.
