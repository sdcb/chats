# Operating Chats v2

See [native operations](native-operations.md) for billing modes, local CLI commands, retention and native process handover.

## Start and protect the instance

The default is one active process on local disk at http://127.0.0.1:5000. Configure `data` and `urls` in `chats.json` in the working directory. `CHATS_DATA` and `CHATS_URLS` override JSON. Startup arguments take precedence, for example `chats serve --urls http://127.0.0.1:5050`. Use the same CHATS_DATA when running maintenance commands. An example file follows.

~~~json
{"data":"./data","urls":"http://127.0.0.1:5000"}
~~~

If another process owns the address, Chats writes one error to stderr and exits with code 1. JSON mode reports `error.type` as `address_in_use`. Check whether Chats is already running before trying a different port. Give each concurrent instance its own data directory.

The first start generates `admin.key` unless you supply a random `CHATS_ADMIN_KEY` (24–256 non-whitespace characters). Until Admin sets a password the setup secret also permits bootstrap administration over HTTP Bearer. Keep the listener private during setup. Changing the file does not reset a password.

Use TLS at the ingress, enforce Secure cookies there if TLS terminates outside Kestrel, disable proxy buffering and suppress request body and credential logging. Trust only operators to configure upstreams. Restrict network egress and protect the entire data directory and backups, which contain plaintext upstream secrets, history, encrypted client keys and session state.

The Dockerfile targets Linux x64. Mount persistent local storage writable by UID 1654.

~~~sh
docker build -t chats:v2 .
docker run --rm -p 127.0.0.1:5000:5000 -v chats-data:/data chats:v2
~~~

`GET /health` checks the gateway schema and reports version and embedded mode. Check upstream availability separately. The server defaults to a readable startup summary and timestamped text logs. Use `chats serve --log-format json`, `CHATS_LOG_FORMAT=json` or `{"logFormat":"json"}` in `chats.json` for structured console output. Precedence is command line, environment, file, then the default `text`. Redirected text output does not use terminal colors. The old usage listing is now available as `chats logs usage`. No prompt or response capture is required for accounting.

## Scheduling and telemetry

Define simple limits in Concurrency policies by global, user, API key, model or channel scope. Start in shadow mode. Enforce rejects immediately with HTTP 429 and `Retry-After: 1`. Off disables the rule. A request must satisfy every enforced policy. Fair mode also limits a user to capacity divided by the distinct active or recently competing users, rounded up. Contenders persist for five seconds. Existing streams continue.

Policies and decisions persist. A same-port takeover inherits active reservations. Independent deployments do not share counts, circuit health or RPM windows. A local admission rejection appears in decisions and may have no usage record. Live requests, admission decisions, channel health and performance refresh every five seconds. Only the selected ranking dimension refreshes every minute. Policies, audit and reconciliation load on demand. Usage detail and global hourly aggregates have separate retention policies.

## Money and reconciliation

Administrators can publish a global symbol and 0–6 maximum decimal places under Site settings → Currency display. The default is $ with up to six decimal places. Changes apply in memory after commit. Other open pages pick them up on their next overview refresh. No exchange rate is applied. To lock either field, set `CHATS_CURRENCY__SYMBOL` or `CHATS_CURRENCY__DECIMALS` before startup, or use nested `currency.symbol` and `currency.decimals` in chats.json. Removing the override restores the saved value on restart.

Amounts and fees are integer micro-units. Rates in storage are micro-units per million tokens. UI prices use the configured currency. One unit equals 1,000,000 micro-units. The symbol and decimal places only change presentation. A binding can replace the extended model rates. Unspecified base input/output rates fall back to the model columns. Cache charges fall back to the input rate. Set expense rates explicitly for cost reporting.

1. Admission precedes an in-memory reservation and a queued SQLite write. A paid request holds the maximum of one micro-unit, the per-call fee and the configured hold. Available funds equal stored balance less active and pending holds. Unlimited users bypass this balance check. A hold is an estimate and final settlement may overdraw the account.
2. The active request stores pricing and destination. A retry rechecks funds and updates the same reservation. Attempts record upstream status separately. Failed attempts do not receive separate upstream cost estimates.
3. For Chat and Responses, cached tokens are a subset of total input. For Messages the read and creation counts are added to ordinary input. Bill ordinary input, cache reads, cache writes and output at their respective rates, then add the per-request fee. Customer rounding carries fractional micro-units across calls per user. Token counting is free.
4. The final transaction writes usage, increments UTC hourly and daily totals, updates the balance and appends any debit once. Normal balance reads use the stored balance. Ordinary failures release the hold. A failed or cancelled request with complete final usage can still incur charges. Ambiguous disconnects, stream errors and missing required usage can leave a pending item. Enable Chat stream usage on the client. Large or opaque responses may exceed the observer limit.
5. Inspect `chats billing pending` and compare the request with upstream evidence before settling. The Concurrency page requires confirmation. The CLI takes the final amount, including fees, in micro-units. Zero releases a hold. Settlement is audited and cannot be repeated. After 35 minutes a stranded active request becomes eligible for manual resolution. A recovered request lacking a usage row gets synthetic status 599.

~~~sh
chats billing pending
chats billing settle REQUEST_ID 120
chats billing reconcile
~~~

Review pending and missingUsage separately even if healthy is true. Reconciliation scans history to compare balances with ledger sums and usage charges with debits. It does not check an upstream invoice or reconstruct missing token counts.

## Storage, backup and rollback

`gateway.db` holds identity, routing, accounting and operations. `chats.db` holds conversations and messages. The development baseline replaces earlier alpha schemas. Start with an empty directory. Keep prior files and their corresponding binary together. Legacy filename recovery only applies to a compatible schema. Gateway timestamps use Unix seconds and conversation timestamps use milliseconds. Migrations use embedded numbered SQL, checksums, transactions and WAL. Gateway schema 2 upgrades compatible schema 1 files. Preserve the original directory before upgrading. Run `chats db rebuild-stats` during maintenance to regenerate usage aggregates from the ledger-linked request rows. This holds a write transaction.

Keep `workspace.key` with the instance or provide the same `CHATS_MASTER_KEY` (32 random bytes encoded as Base64) at import, startup and recovery. The gateway checks its fingerprint at startup. Paired snapshots include the file when present. Protect the entire snapshot as carefully as active credentials. For an external master key, store a separate secure backup. Individual database backups omit the key. Restore it before starting Chats. Never replace the master key in place.

~~~sh
chats db status
chats db schema
chats db integrity-check
chats db backup gateway-snapshot.db
chats db backup history-snapshot.db --chats
~~~

The history backup flag `--chats` also accepts the earlier alias `--playground`. Status, schema and integrity-check target the gateway. The backup command uses SQLite online backup, validates a temporary copy and refuses to overwrite a destination. Each database has its own snapshot time. Quiesce writes for a coordinated pair. Keep the setup key separately if still active.

Before an upgrade, preserve both snapshots and the old executable. Restore into a new empty directory with the service stopped. Rename the pair to gateway.db and chats.db. Restore workspace.key or the external master key. Never copy live WAL sidecars into a restore. Set CHATS_DATA, run `chats db migrate` followed by `chats doctor`, then verify login, a known conversation, ledger and pending items before switching traffic. To roll back, start the previous binary with its matching pre-upgrade snapshots. Account for any intervening writes. No automatic downgrade is provided.

## Shared capacity

Use a named pool to cover models or channels sharing hardware. Empty lists match all. Specifying both applies their intersection. Saving the same name replaces its policy. Start in shadow and set off to disable. Existing waiters use their policy snapshot. Five-scope policies still reject immediately. Each request must pass all enforced checks.

Target controls fair share under contention. Limit is a hard ceiling. Reserve protects slots for users with no active request. The existing perUser field caps active requests. maxQueuedPerUser caps waiting requests independently and defaults to zero. These two caps and rolling 60-second RPM use zero for unlimited. Set both queue size and wait seconds above zero for bounded waiting. Less represented users take precedence, then FIFO for ties. Queue overflow, expiry and RPM exhaustion return HTTP 429 with Retry-After 1. A WebSocket error carries retry guidance in its frame. Shadow decisions estimate pressure without simulating a complete queue. Counters reset on restart.

## Fair scheduling

Create a shared pool at /policies. New API concurrency settings and history are not imported. Existing Chats pools keep their active caps. Edit or switch modes in the list. Delete removes the configuration. History is keyed by pool name and mode, so use a different name for an unrelated replacement.

Open /concurrency for current requests, per-user rankings and five linked charts. Select a pool, a mode and a window of 1h, 6h, 24h, 7d or 30d. Hover or use arrow keys to compare a time across charts. Missing samples appear as gaps. Shadow hits indicate potential contention and requests continue. Each matching pool counts an admission attempt, so totals across pools or retries can exceed the number of client requests. Queue percentiles include only attempts that entered the queue, including timeouts and cancellations. Waits over one second round up to 100 ms buckets. TTFT and decode speed are arithmetic means of available successful final-attempt measurements, using whole-turn elapsed time.

The journal worker writes minute aggregates to logs.db and prunes them after 30 days. Journal size pressure may evict older samples sooner. The current partial minute is visible from memory. Abrupt termination or a journal outage can lose recent samples. No one needs to keep a browser open. Aggregates are diagnostic data and are excluded from the billing backup.

## Monitoring and maintenance

~~~json
{
  "maxBodyMiB":64, "currency":{"symbol":"$","decimals":6}, "missingUsage":"pending",
  "healthIntervalSeconds":30, "backupIntervalMinutes":0,
  "backupKeep":7, "diagnosticRetentionDays":0
}
~~~

The pending default retains ambiguous holds. Choosing release waives missing-usage charges. Account and key holds are estimates. Final usage can exceed either budget. The monitor samples the latest 10,000 requests within 24 hours. TTFT percentiles use observations with first-byte data. Decode speed aggregates output after the first token over elapsed streaming time after TTFT. Inspect individual attempts for cumulative elapsed times.

~~~sh
chats stats
chats logs
chats logs REQUEST_ID
chats probe channel 1
chats probe channel 1 --protocol responses-stream
chats probe channel 1 --suite full
chats db snapshot ./protected-backups
~~~

Set a same-origin absolute health path such as /ready to opt into periodic unauthenticated GETs. A blank path disables automatic checks. Manual light probes default to /health. Three consecutive failed periodic checks temporarily suppress all protocols on that channel. Disabled channels are excluded from new routes and scheduled checks. Manual tests still work. Full probes use synthetic prompts on the highest-priority applicable binding for each configured protocol, including two WS turns where supported. They can incur upstream cost outside customer billing. Inspect results for each protocol before relying on it. Forward WebSocket upgrades through the reverse proxy.

Enable automatic paired backups by setting backupIntervalMinutes above zero. Snapshots run on startup and periodically under the data directory in snapshots/. Each database is verified independently. Quiesce writes for a common point in time. Keep off-host copies. Rotation applies to automatic snapshots. Setting diagnosticRetentionDays above zero cleans up legacy gateway decisions, completed attempt details and expired sessions daily. It does not control logs.db. See the [New API import guide](new-api.md).

## Channel checks

Gateway schema 6 removes the redundant applied flag. Back up and stop the previous instance first. Existing selected channel capabilities become positive defaults. Unselected capabilities become automatic and can now receive traffic. Before switching traffic, review dedicated channels and use explicit bans or binding allowlists for strict isolation. Existing per-model overrides and binding restrictions remain in force. A credential or endpoint change clears observations and retains manual policy.

The protocol editor groups checks by family. The count shows explicit policies at the selected level. Collapsing a family preserves edits and has no effect on which probes run. Web Search is opt-in for bulk tests and excluded from CLI full checks. Individual web checks send a public synthetic query and may incur search fees. Tool Search uses two deferred fixture tools and never invokes them. CLI examples follow.

```sh
chats probe channel 1 --protocol responses-tool-search
chats probe channel 1 --protocol messages-tool-search
# The next two perform billable web searches on supporting providers.
chats probe channel 1 --protocol responses-web-search
chats probe channel 1 --protocol messages-web-search
```

Gateway schema 5 adds nullable diagnostic summaries to probes and per-model capability results. Back up and stop the previous server before upgrading. Historical checks have no summary. Retest and save to populate one. The server uses local descriptions, recognized error codes, types and field names. It discards raw error messages. An HTTP status describes a received response, including a rejected WebSocket handshake. A socket event or local transport failure may have no HTTP status. Ambiguous base protocol rejections with HTTP 400 can incur one extra request.

Admin POST /api/channels/discover lists models. POST /api/channels/probe streams newline-delimited JSON for up to 32 models, with three concurrent checks per process. Disable reverse proxy response buffering for this endpoint. Stop cancels outstanding work and keeps completed results in the editor. An upstream may still bill requests already sent.

Save on the same instance. Receipts are bound to the administrator, channel revision, endpoint, credential and model. The process holds up to 8,192 results for up to two hours. Repeat checks after eviction or restart. A stale review fails the entire save. When changing the endpoint, replace or explicitly clear the saved key. Changing credentials or URL resets draft checks.

## Public homepage

GET /api/site returns public settings only. Admin POST /api/site requires the current revision and records an audit entry. A stale draft is rejected. Reopen Site settings to load the latest revision. The gateway database and its backups include these settings. The displayed base URL is informational and does not change upstreams. Use only public material, including in Markdown and footer text. The gateway serves the fixed mark and does not load remote HTML.

## Runtime logs

Each running server writes console summaries and keeps recent diagnostics in `logs.db` under the selected data directory. Use **Runtime logs** as an administrator. Click a request ID to trace attempts and queue events, expand a row for token and timing details, or follow the latest 100 rows every two seconds. Export page saves just the current view. GET /api/diagnostics accepts the CLI filter names without the leading dashes and an exclusive before ID.

~~~json
{
  "logFormat": "text",
  "logDetailed": false,
  "logQueueCapacity": 16384,
  "logRetentionDays": 14,
  "logMaxMiB": 2048
}
~~~

Set these in chats.json, or use environment variables such as CHATS_LOGDETAILED=true or CHATS_LOGMAXMIB=512. Detailed text includes token counts, TTFT, decode speed, micro-unit charge, wait and retries. The JSON console formatter puts fields under State. Standard output can be captured by the service manager. There is no separate rotating text file.

~~~sh
chats logs
chats logs -f
chats logs --kind inference --user alice --model Demo --channel 3 --since 30m
chats logs --status 429 --since 1h
chats logs --level warning --limit 20
chats logs --slow 5s --json
chats logs --request-id REQUEST_ID
chats logs stats --since 1h
chats logs top users --since 24h
chats logs top errors
chats logs latency --group-by channel --since 6h --json
chats logs concurrency --group-by user
chats logs export --since 1h --format jsonl > events.jsonl
chats logs usage
chats logs REQUEST_ID
~~~

Run in the server working directory or set CHATS_DATA. List shows the newest 50 by default. Follow streams new matches in order. Export walks the retained rows oldest first up to the starting high-water mark. Use --json for arrays or --format jsonl for streams. Follow with --json emits JSON lines. Filters combine with AND. Duration suffixes are ms, s, m, h and d. Names are exact. Channels also accept numeric IDs. Levels are info below 400, warning for 4xx including 499 and error from 500. Kinds are http, inference, attempt, queue and system.

Stats count HTTP and inference completions by default. Top errors groups those failures by status. Top users, latency and concurrency use inference events. Groups include total duration percentiles in milliseconds, count, errors, peak global active turns sampled on admission, queued count and retry count. A grouped peak measures total server pressure seen by the group. It is not a per-user concurrency maximum. Choose a time window on large journals. Legacy logs usage returns the latest 50 billing entries as JSON. A positional request ID returns the attempts array with legacy fallback.

A single background writer batches up to 256 records approximately every 100 ms in WAL mode. The queue is bounded. Full queues and failed writes can lose diagnostics. The dashboard reports pending events, drops and write failures since startup. The writer retries automatically. On shutdown it gets up to three seconds to flush. A forced exit may lose the tail. The console queue can also drop messages under backpressure.

Age and size pruning run in bounded batches. The cap is a target for SQLite pages, not a hard filesystem quota. The WAL and long-running readers can increase actual space. Size pressure can expire rows before the age limit. Reserve disk space for all databases. Paired backups omit logs.db. Retain a separate export if needed. Treat usernames, channel names, usage and IDs as sensitive. Request and response bodies, headers and query strings are excluded from the journal. Health, static assets and the log viewer's own polling do not generate routine access entries.

## Site icon

In Site settings, upload a file, drop it on the icon panel or paste SVG source. Try [Aurora](../examples/site-icons/aurora.svg) and [Mandarin](../examples/site-icons/mandarin.svg) as supplied. Enable the rounded accent background for [White Kite](../examples/site-icons/white-kite.svg). Restore default returns to the Chats bubble in the site accent. Publish to update the homepage, login, sidebar, empty Playground and favicon.

Use a static SVG up to 64 KiB with a viewBox or numeric dimensions. Convert text to paths and CSS to presentation attributes before upload. Shapes and local gradients are supported. Scripts, links, external resources, embedded images, style rules, animation and DTDs are rejected. Treat all icon content as public. The gateway stores the source in the site preference and caches the rendered image in memory. Clients revalidate the image with an ETag.

## Public model catalog

Visitors can open `/catalog` or read `GET /api/catalog` without signing in. Only enabled models with effective capabilities on enabled channels are eligible. By default, models with a user allowlist are hidden. An explicit **Show in public model catalog** setting overrides this default even if the allowlist later changes. Check unrestricted model names and prices before making the site accessible. Keep descriptions free of internal information.

The catalog combines confirmed capabilities across eligible routes and lists distinct customer prices. A single route may support only a subset of those capabilities. Base indicates the ordinary protocol endpoint. WebSocket and Compact can be available independently. Identical cache and input rates are shown once. Zero per-call fees are omitted. Listing a model does not authorize calls. Use `/v1/models` with your own key to check access.

This update adds model metadata in gateway schema 3. Back up your data and stop the previous server before upgrading from schema 2. Same-port takeover requires matching schema versions.

## Model routing

Use the administrator's **Model routing** page at `/routes`. Existing `/models` and `/channels` bookmarks open the same view. Drag a model port to a channel or click the port and then the channel. Click a name for the full editor. Click a line or an upstream ID to edit that pair. To disconnect it, choose **Remove binding** at the bottom left of the drawer and confirm the model, channel and upstream ID. This keeps both the model and the channel. **Discover models** fetches suggestions without creating bindings. Each public model can map to one upstream ID per channel. Channels with more than five bindings start collapsed. Search expands matching rows. List mode is the default on phones.

Solid lines show the highest eligible priority by configuration. Actual selection also depends on caller access, required capabilities and runtime health. A channel supplies defaults. A channel or model ban always wins. Binding allowlists can narrow access further. Enable and disable switches take effect immediately for new routing decisions. The admin-only load endpoint returns aggregate active counts and enforced channel limits every five seconds while this view is visible. Probe time shows the most recent successful measurement on refresh. Gateway schema 4 removes the channel maintenance column. Back up the database and stop the previous server before upgrading. Previously paused channels become disabled. Re-enable them explicitly when ready.
