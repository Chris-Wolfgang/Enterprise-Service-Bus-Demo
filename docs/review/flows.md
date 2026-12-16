# Review flow map — Enterprise-Service-Bus-Demo

The thorough code review (`claude-sessions/standards/code-review.md`) uses this map. A **file pass** reads every file. A **flow pass** traces each flow below end to end, through every file it crosses, and checks the invariants listed against it. When a reviewer finds a flow that is missing, they add it here in the ledger PR.

The repo is an app, not a library: a Blazor Server demo (`EsbDemo.Web`) of five systems (CRM, ERP, e-commerce, customer portal, data warehouse, plus a WMS tab) talking over a mock in-memory bus (`MonitorService`), with a small `netstandard2.0` core (`EsbDemo.Core`) for configuration models and `PlaceholderResolver`. Each system keeps its data in an EF Core in-memory database.

## Areas

A file belongs to the first area whose pattern it matches.

| # | Area | Paths | Files | Lines (approx.) |
|---|---|---|---|---|
| 1 | app-docs | `src/`, `tests/`, `benchmarks/`, `examples/`, `docs/`, `docfx_project/`, `changelog/`, root `*.md`, `LICENSE` | 156 | 12,000 |
| 2 | ci-build | `.github/` (incl. `release-apps.json`), `scripts/`, `.githooks/`, `.config/`, and the root build and config files (`Directory.Build.props`, `.editorconfig`, `.globalconfig`, `BannedSymbols.txt`, `global.json`, `*.slnx`, `coverlet.runsettings`, `.gitleaks*`, `.gitattributes`, `.gitignore`, `.template-version`) | 63 | 14,700 |

## Invariants

| Id | Name | Meaning |
|---|---|---|
| I1 | bus-thread-safety | `MonitorService` is a singleton shared by every circuit: all its collections are touched only under `_gate`; connector handlers, auto-responses and timeouts run after the lock is released; `GetEntries` / `GetAccounts` / `GetKnownAccounts` return snapshots. |
| I2 | delivery | `Publish` delivers to every app whose config subscribes to the topic; the source app logs its own copy but its handler is not called; an offline subscriber queues the message and `SetOnline(true)` flushes the queue in order; each subscriber gets its own copy of the fields. |
| I3 | no-reply-storms | Only user-initiated messages fire `AutoResponses`, so replies never trigger further replies; each auto-response is delayed by `AutoResponseDelay`. |
| I4 | account-tracking | An `account.create` waits `AccountCreateTimeout` for the matching `account.created` (by correlation ID) and then resolves or times out exactly once; `SetBus` cancels and disposes pending waits and clears tracking but keeps the seeded `_existingAccounts`. |
| I5 | faults-observed | A handler, auto-response or timeout task that faults is logged, never lost or left unobserved, and never takes the bus or the circuit down. |
| I6 | ui-marshalling | `OnChanged` can fire on a thread-pool thread: components subscribe through `AppOnlineWatch` / `InvokeAsync`, unsubscribe on dispose, and a refresh fault is logged (`Home.LogRefreshFault`). No component leaks a subscription. |
| I7 | config-contract | `config/apps.json` and `config/topics.json` load once at startup (`ConfigService.LoadAsync`), match the C# models in `EsbDemo.Core/Config`, and every topic an app publishes or subscribes to exists; the shipped config is what the tests load (`tests/Shared/ShippedConfig`). |
| I8 | deterministic-placeholders | `PlaceholderResolver.Resolve` is culture-invariant, draws a random number only when its token is present, and returns null or empty templates unchanged; time comes from `TimeProvider` so tests control it. |
| I9 | data-mapping | Each connector maps the canonical bus fields to and from its own entity (`CrmAccount`, `CustMast`, `ECommerceCustomer`, `PortalCustomer`, `DwCustomer`) without losing or mis-assigning a field; seed data agrees across systems on shared customer numbers. |
| I10 | fail-closed | A CI or release gate that cannot evaluate fails instead of passing; the release publishes exactly the apps and runtimes in `release-apps.json`, and the reproducible-build check compares the same list. |

## Flows

| Id | Flow | Path | Invariants |
|---|---|---|---|
| F1 | Startup | `Program.cs` → DI (`TimeProvider`, `ConfigService`, `MonitorService`, the five connectors, `AddDbContextFactory<*DbContext>` in-memory) → `ConfigService.LoadAsync` → `EnsureCreatedAsync` + `SeedData` per system → `TrackExistingAccount` for ERP customers → Razor components | I7 I9 I4 |
| F2 | Publish from a tab | `CrmTab` / `ErpTab` / `ECommerceTab` / `CustomerPortalTab` / `DataWarehouseTab` / `WmsTab` (+ `TabFields`) → connector `Publish*` (e.g. `CrmConnector.PublishAccountUpdated`) → `MonitorService.Publish` → `AddEntry` (cap `MaxEntries`) → `DeliverToSubscriber` → `InvokeHandlers` → `NotifyChanged` | I1 I2 I5 I6 I9 |
| F3 | Inbound message to a system | `MonitorService.RegisterHandler` → connector `HandleInboundAsync` (e.g. `CrmConnector.CreateFromEsbAsync`) → `IDbContextFactory` → entity insert or update | I1 I5 I9 |
| F4 | Compose from the app panel | `AppPanel` → `ActionDialog` (`PlaceholderResolver`, `FieldConfig`) → `ActionDialogResult` → `MonitorService.PublishAndApplyAsync` → source handler then `Publish` | I8 I2 I5 |
| F5 | Offline apps and queueing | `SetOnline(false)` → `Publish` queues `QueuedMessage` → `GetQueuedCount` → `SetOnline(true)` → `FlushQueuedMessage` → handlers | I1 I2 I6 |
| F6 | Auto-responses and account create | `TriggerAutoResponse` (`AutoResponse` config) → `PublishAutoResponseAsync` after `AutoResponseDelay`; `TrackAccountCreate` → `WatchAccountCreateTimeoutAsync` → `ResolveAccountCreated` / timeout → `AccountRecord`; `UpdateAccountOnUpdated` | I3 I4 I5 I1 |
| F7 | Monitor UI and bus switch | `Home.razor` / `Home.razor.cs` → `GetEntries` / `GetAccounts` / `GetKnownAccounts` → `MonitorEntry` rendering, `wwwroot/js/monitor.js` scroll → `SetBus` reset; `ReconnectModal`, `Error`, `NotFound` | I6 I4 I1 |
| F8 | Test suites | `EsbDemo.Core.Tests.Unit` (`ConfigModelTests`, `PlaceholderResolverTests`) → `EsbDemo.Web.Tests.Unit` (bUnit components, connectors, services, `ProgramTests`, `TestSupport`) → `EsbDemo.Tests.Fuzz` → Stryker | I1 I2 I3 I4 I7 I8 I10 |
| F9 | Release | `release.yaml` → read `.github/release-apps.json` → self-contained publish per runtime (`win-x64`, `linux-x64`, `osx-arm64`) → archive, hash, attest → attach to release; `reproducible-build.yaml` publishes twice and compares; `docfx.yaml` | I10 |
| F10 | CI gates | `pr.yaml` (secrets scan, Detect .NET Projects, changelog fragment, InspectCode, Stages 1–5 with the coverage gate, DevSkim) → `scripts/build-pr.ps1` → stryker, fuzz, benchmarks, CodeQL, semgrep, scorecard, license audit, sbom | I10 |
| F11 | Repo tooling | `scripts/` (`changelog.ps1`, `format.ps1`, `pin-actions.ps1`, `restack.ps1`, `security-alerts.ps1`, `tfm-parity.ps1`, `upgrade.ps1`, `third-party-notices.ps1`, `Setup-*.ps1`, `Fix-BranchRuleset.ps1`, `Validate-DocsDeploy.ps1`) and `.githooks/pre-commit` | I10 |
