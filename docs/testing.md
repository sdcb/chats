# Release checks

Run from the repository root with the .NET 10 SDK, Node 24 and the native toolchain for the target OS. Replace `linux-x64` below with the local RID. The xUnit v3 project uses Microsoft.Testing.Platform. It launches copies of the published executable with temporary data directories and Kestrel loopback upstreams. Tests have no project reference to either production executable. Publish again after changing production code.

~~~sh
dotnet eng/Build.cs publish linux-x64
dotnet eng/Build.cs test linux-x64
~~~

After the publish step, `dotnet test` at the repository root and Visual Studio Test Explorer also run the default suite for the host RID. To run one class use `dotnet test --project tests/Chats.Tests.csproj --filter-class TransportTests`. JSON fixtures use synthetic credentials. The launcher tests run offline against the paired native migration tool.

## Explicit tests

The default suite includes SQLite migration. Explicit cases cover a million synthetic usage rows, additional tools and a separate build. Run these commands after the Release test build above. The PostgreSQL rehearsal starts a temporary PostgreSQL 16 container bound to loopback and removes it after the run. Browser screenshots go to `artifacts/screenshots`.

~~~sh
dotnet test --project tests/Chats.Tests.csproj -c Release --no-build --explicit only --filter-method MigrationTests.PostgreSQL
pwsh tests/bin/Release/net10.0/playwright.ps1 install chromium
dotnet test --project tests/Chats.Tests.csproj -c Release --no-build --explicit only --filter-class BrowserTests
dotnet publish src/Chats -c Release -r linux-x64 -p:BuildFrontend=false -p:EmbedFrontend=false -o artifacts/external
dotnet test --project tests/Chats.Tests.csproj -c Release --no-build --explicit only --filter-method SmokeTests.External
~~~

To run every case with the prerequisites installed use `dotnet test --project tests/Chats.Tests.csproj -c Release --explicit on`. Run the optional loopback benchmark separately with `dotnet eng/Load.cs artifacts/linux-x64/chats`.

## Coverage

| Suite | Evidence |
|---|---|
| SmokeTests | Standalone copied executable, asset routing, API keys, model alias, JSON and byte-exact fragmented SSE, early flush, cancellation, errors, 24 requests with eight workers, backup and restart |
| GatewayTests | Native usage formats, multiline events, cache pricing, protocol grants, fallback, contested funds, missing usage, manual settlement, shadow and enforced limits, two-user fairness, 48 streamed requests with eight workers |
| DraftTests | Incremental NDJSON, concurrency, draft credentials, rollback, unbound models and independent compaction routes |
| CapabilityTests | Discovery, separate model scopes, dry probe, override, conflict, throttle, binding eligibility and credential rotation |
| TransportTests | Two WS turns, cancellation, shared HTTP queue, overflow, timeout, RPM, gzip, zstd, compact, key budget, diagnostics, disabled channels and circuit isolation |
| StartupTests.MaintenanceAndSnapshotRotation | Scheduled HTTP health check, pruning and paired snapshot rotation on restart |
| MigrationTests | Disposable SQLite and PostgreSQL 16, interactive and unattended import, cancellation, replacement and backup, active instance refusal, restricted identities and keys, homepage, pricing, login and balances |
| WorkspaceTests | One million synthetic rows, cursor page, request lookup, personal and global summaries and rebuild |
| HistoryTests | Bootstrap retirement, session revocation, ordinary user permissions, cross-account isolation, two sessions, immutable replies, branch selection, online backup and clean restore, checksum rejection |
| StartupTests | Text and JSON startup, configuration precedence, compatible file layouts, committed WAL, name collisions and obsolete schema refusal |
| StartupTests.StaleReservation | Baseline schema, simulated stale reservation and synthetic recovery row |
| BrowserTests | Chromium appearance, resize, dismiss, stop, discard, save and reopen, capability settings, monitoring tabs, setup, response rendering, fee, regenerate, fork, branch navigation and reload, Chinese and English, mobile layout, regular user |
| eng/Load.cs (optional) | Eight accounts, 320 mixed JSON/SSE calls at each of 8, 16 and 32 clients, end-to-end latency percentiles and final ledger check |
| DiagnosticsTests | Metadata filters, credential and body redaction, live follow, console JSON, retention, disk pressure, bounded queue and recovery during accounting |
| container job | Linux x64 image startup, health, embedded UI and doctor |

The v2 workflow builds and tests both asset modes on Windows x64, Linux x64/arm64 and macOS arm64. Chromium runs on Linux x64. The publish log records executable, ZIP and web asset bytes. Smoke prints elapsed time from process launch to listener and health. Runner timing is diagnostic only. These bounded fixtures do not establish sustained production capacity, upstream compatibility, or financial correctness against real invoices.

## Native process, accounting and load tests

The EngineTests suite uses temporary data and real child processes. It checks three billing modes, permission boundaries, retention, rejected replacements, close code 1012, interrupted reservations, writer recovery, exactly-once manual resolution and recovery of a completion after the successor exits.

Run the following from the repository root with a published native executable. On Linux replace the example path with artifacts/linux-x64/chats. These tests use synthetic accounts and local mock traffic.

~~~sh
dotnet eng/Takeover.cs artifacts/win-x64/chats.exe 100
dotnet eng/Throughput.cs artifacts/win-x64/chats.exe balanced 1200
dotnet eng/Throughput.cs artifacts/win-x64/chats.exe durable 1200
dotnet eng/Throughput.cs artifacts/win-x64/chats.exe async 1200
dotnet eng/Throughput.cs artifacts/win-x64/chats.exe balanced 50000
dotnet eng/Throughput.cs artifacts/win-x64/chats.exe async 50000
dotnet eng/Scale.cs artifacts/win-x64/chats.exe 1000000
~~~

Takeover checks the PID and balance each round. A paused SSE response spans the cutover. A new generation runs on the successor and an idle WebSocket checks the 1012 handshake. Concurrent live probes open fresh TCP connections without retries. This does not cover every possible race on existing keep-alive connections.

Short throughput runs use 1, 8, 32, 128 and 512 workers. Compare inclDrainRps for accounting throughput. HTTP completion alone can overstate async performance. With at least 50,000 samples balanced and durable use 32 workers. The async variant instead blocks SQLite writes during 5,000 attempts, checks overload responses, releases the lock and verifies charges. Scale creates three keys and ten usage rows per account. Allow several GiB of disk and memory for the largest run.

### Local Alpha 5 observations

A Windows x64 NativeAOT development run completed 100 transfers with 200 charged generations, 100 restart handshakes and 6,343 successful live probes. A separate Linux x64 container run checked readiness after each of 100 transfers. The Windows balanced long run reached 1,531 settled requests/s including drain with 32 workers, a 0.77 ms mean to response headers and no foreground Store commands on the marked API-key path. The overload run admitted 4,011 and refused 989, then reconciled all admitted requests. The million-account fixture reported 1,002,937,472 managed bytes after loading three million keys and ten million usage rows. These observations use different development builds and synthetic upstreams. They are local measurements, not service guarantees.
