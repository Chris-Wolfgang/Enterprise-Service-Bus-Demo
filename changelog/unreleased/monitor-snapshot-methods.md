type: internal

`MonitorService.Entries`, `Accounts` and `KnownAccounts` are now the methods `GetEntries()`, `GetAccounts()` and `GetKnownAccounts()`, because each call copies the log or account set (InspectCode S2365).
