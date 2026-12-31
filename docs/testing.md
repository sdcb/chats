# Release checks

Run from the root with an isolated loopback listener and ephemeral data. All test upstreams are local. Build on each target OS with Node 24, .NET 10 SDK, a native toolchain and Python 3.12.

~~~sh
dotnet eng/Build.cs publish linux-x64
python -m pip install websockets==15.0.1 zstandard==0.24.0
dotnet eng/Build.cs test linux-x64
python -m pip install playwright
python -m playwright install chromium
python tests/browser.py artifacts/linux-x64/chats
python eng/load.py artifacts/linux-x64/chats
dotnet publish src/Chats -c Release -r linux-x64 -p:BuildFrontend=false -p:EmbedFrontend=false -o artifacts/external
python tests/smoke.py artifacts/external/chats --external
~~~

| Suite | Evidence |
|---|---|
| smoke.py | Standalone copied executable, asset routing, API keys, model alias, JSON and byte-exact fragmented SSE, early flush, cancellation, errors, 24 requests with eight workers, backup and restart |
| gateway.py | Native usage formats, multiline events, cache pricing, protocol grants, fallback, contested funds, missing usage, manual settlement, shadow and enforced limits, two-user fairness, 48 streamed requests with eight workers |
| draft.py | Incremental NDJSON, concurrency, draft credentials, rollback, unbound models and independent compaction routes |
| capabilities.py | Discovery, separate model scopes, dry probe, override, conflict, throttle, binding eligibility and credential rotation |
| transport.py | Two WS turns, cancellation, shared HTTP queue, overflow, timeout, RPM, gzip, zstd, compact, key budget, diagnostics, maintenance and circuit isolation |
| maintenance.py | Scheduled HTTP health check, pruning and paired snapshot rotation on restart |
| eng/test-migration.py | Disposable SQLite and PostgreSQL 16, read-only snapshot, MFA and IP restriction rejection, dry run, import, verification, login and balance checks |
| history.py | Bootstrap retirement, session revocation, ordinary user permissions, cross-account isolation, two sessions, immutable replies, branch selection, online backup and clean restore, checksum rejection |
| startup.py | Text and JSON startup, configuration precedence, compatible file layouts, committed WAL, name collisions and obsolete schema refusal |
| recovery.py | Baseline schema, simulated stale reservation and synthetic recovery row |
| browser.py | Chromium appearance, resize, dismiss, stop, discard, save and reopen, capability settings, monitoring tabs, setup, response rendering, fee, regenerate, fork, branch navigation and reload, Chinese and English, mobile layout, regular user |
| eng/load.py (optional) | Eight accounts, 320 mixed JSON/SSE calls at each of 8, 16 and 32 clients, end-to-end latency percentiles and final ledger check |
| container job | Linux x64 image startup, health, embedded UI and doctor |

The v2 workflow builds and tests both asset modes on Windows x64, Linux x64/arm64 and macOS arm64. Chromium runs on Linux x64. The publish log records executable, ZIP and web asset bytes. Smoke prints elapsed time from process launch to listener and health. Runner timing is diagnostic only. These bounded fixtures do not establish sustained production capacity, upstream compatibility, or financial correctness against real invoices.

Run the importer rehearsal with Docker available. It starts a temporary PostgreSQL instance published only on loopback.

~~~sh
python -m pip install bcrypt argon2-cffi
dotnet eng/Build.cs publish linux-x64
python eng/test-launcher.py artifacts/linux-x64/chats
CHATS_MIGRATE_PATH="$PWD/artifacts/chats-migrate-linux-x64" python eng/test-migration.py artifacts/linux-x64/chats --launcher
~~~

Site checks cover public reads, administrator-only publishing, conflicting revisions, invalid addresses, browser preview, visitor color inheritance, mobile width and Markdown rendering. The PostgreSQL fixture checks HTML conversion and import verification.

Run `python tests/diagnostics.py <binary>` for console summaries, JSON fields, redaction, filtering, aggregation, live follow, retention, volume pressure, blocked storage and recovery with accounting. The browser suite exercises follow and request drill-down. The optional eng/load.py loopback test checks 960 completions and attempts against billing.
