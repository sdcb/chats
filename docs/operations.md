# Operating Chats v2

## Start and protect the instance

The default is one active process on local disk at http://127.0.0.1:5000. Configure `data` and `urls` in `chats.json` in the working directory. `CHATS_DATA` and `CHATS_URLS` override JSON. Startup arguments take precedence, for example `chats serve --urls http://127.0.0.1:5050`. Use the same CHATS_DATA when running maintenance commands. An example file follows.

~~~json
{"data":"./data","urls":"http://127.0.0.1:5000"}
~~~

The first start generates `admin.key` unless you supply a random `CHATS_ADMIN_KEY` (24–256 non-whitespace characters). Until Admin sets a password the setup secret also permits bootstrap administration over HTTP Bearer. Keep the listener private during setup. Changing the file does not reset a password.

Use TLS at the ingress, enforce Secure cookies there if TLS terminates outside Kestrel, disable proxy buffering and suppress request body and credential logging. Trust only operators to configure upstreams. Restrict network egress and protect the entire data directory and backups, which contain plaintext upstream secrets, history, keys in digest form and session state.

The Dockerfile targets Linux x64. Mount persistent local storage writable by UID 1654.

~~~sh
docker build -t chats:v2 .
docker run --rm -p 127.0.0.1:5000:5000 -v chats-data:/data chats:v2
~~~

`GET /health` checks the gateway schema and reports version and embedded mode. Check upstream availability separately. The server defaults to a readable startup summary and timestamped text logs. Use `chats serve --log-format json`, `CHATS_LOG_FORMAT=json` or `{"logFormat":"json"}` in `chats.json` for structured console output. Precedence is command line, environment, file, then the default `text`. Redirected text output does not use terminal colors. Maintenance commands retain their existing output formats. No prompt or response capture is required for accounting.

## Scheduling and telemetry

Define policies in Concurrency by global, user, API key, model or channel scope. Start in shadow mode. Enforce rejects immediately with HTTP 429 and `Retry-After: 1`. Off disables the rule. A request must satisfy every enforced policy. Fair mode also limits a user to capacity divided by the distinct active or recently competing users, rounded up. Contenders persist for five seconds. Existing streams continue.

Policies and decisions persist. Active counts and channel health are process-local. Two overlapping deployments do not share counters. Use a single traffic owner and drain the old instance at cutover. A local admission rejection appears in decisions and may have no usage record. The dashboard polls every five seconds, shows recent decisions and audit entries, and aggregates the last 24 hours by user, model or channel. No automatic retention policy is enabled.

## Money and reconciliation

Amounts and fees are integer micro-USD. Rates in storage are micro-USD per million tokens. UI pricing uses USD. A binding can replace the extended model rates. Unspecified base input/output rates fall back to the model columns. Cache charges fall back to the input rate. Set expense rates explicitly for cost reporting.

1. Admission precedes a short SQLite write transaction. A paid request holds the maximum of one micro-USD, the per-call fee and the configured hold. Available funds equal stored balance less active and pending holds. Unlimited users bypass this balance check. A hold is an estimate and final settlement may overdraw the account.
2. The active request stores pricing and destination. A retry rechecks funds and updates the same reservation. Attempts record upstream status separately. Failed attempts do not receive separate upstream cost estimates.
3. For Chat and Responses, cached tokens are a subset of total input. For Messages the read and creation counts are added to ordinary input. Bill ordinary input, cache reads, cache writes and output at their respective rates, then add the per-request fee. Customer rounding carries fractional micro-USD across calls per user. Token counting is free.
4. The final transaction writes usage, increments UTC hourly and daily totals, updates the balance and appends any debit once. Normal balance reads use the stored balance. Ordinary HTTP failures release the hold. Ambiguous disconnects, stream errors and missing required usage can leave a pending item. Enable Chat stream usage on the client. Large or opaque responses may exceed the observer limit.
5. Inspect `chats billing pending` and compare the request with upstream evidence before settling. The Concurrency page requires confirmation. The CLI takes the final amount, including fees, in micro-USD. Zero releases a hold. Settlement is audited and cannot be repeated. After 35 minutes a stranded active request becomes eligible for manual resolution. A recovered request lacking a usage row gets synthetic status 599.

~~~sh
chats billing pending
chats billing settle REQUEST_ID 120
chats billing reconcile
~~~

Review pending and missingUsage separately even if healthy is true. Reconciliation scans history to compare balances with ledger sums and usage charges with debits. It does not check an upstream invoice or reconstruct missing token counts.

## Storage, backup and rollback

`gateway.db` holds identity, routing, accounting and operations. `chats.db` holds conversations and messages. Stop the previous service and back up the matching databases before upgrading. On startup or `chats db migrate`, the schema identifies an early PoC gateway named `chats.db`. It moves to `gateway.db` first. Earlier `playground.db` files then move to `chats.db`. SQLite checkpoints WAL before moving each file. Each move refuses to overwrite another database. If both names contain candidates for the same role, check the backups and restore the intended pair to an empty directory. Do not start the older binary against the renamed files. Do not mix files from different installations. Gateway timestamps use Unix seconds and conversation timestamps use milliseconds. Migrations use embedded numbered SQL, checksums, transactions and WAL. Never edit an applied migration.

~~~sh
chats db status
chats db schema
chats db integrity-check
chats db backup gateway-snapshot.db
chats db backup history-snapshot.db --chats
~~~

The history backup flag `--chats` also accepts the earlier alias `--playground`. Status, schema and integrity-check target the gateway. The backup command uses SQLite online backup, validates a temporary copy and refuses to overwrite a destination. Each database has its own snapshot time. Quiesce writes for a coordinated pair. Keep the setup key separately if still active.

Before an upgrade, preserve both snapshots and the old executable. Restore into a new empty directory with the service stopped. Rename the pair to gateway.db and chats.db. Never copy live WAL sidecars into a restore. Set CHATS_DATA, run `chats db migrate` followed by `chats doctor`, then verify login, a known conversation, ledger and pending items before switching traffic. To roll back, start the previous binary with its matching pre-upgrade snapshots. Account for any intervening writes. No automatic downgrade is provided.
