# Native gateway operations · Alpha 5

## Start and replace a process

For an upgrade from an older alpha, back up the data directory, drain traffic, stop the old process and start the new executable normally. Test restore separately. Only use live replacement between builds with compatible schemas and the same handover protocol.

Run each version from its own directory, with the same local data path, account, settings and explicit HTTP listener. A stable TLS ingress can continue to target the same port. For example, in two native Linux terminals:

~~~sh
CHATS_DATA=/srv/chats/data /opt/chats/a/chats serve --port 5002
CHATS_DATA=/srv/chats/data /opt/chats/b/chats serve --port 5002 --take-over
~~~

On Windows use the same commands after setting `$env:CHATS_DATA` to an absolute path, with the corresponding executable paths. Use a private directory accessible only to the service account. The CLI and listener transfer use local same-user named pipes. Treat anyone with access to the data directory or account as a trusted administrator. Never delete the lock files to force an upgrade.

* The successor receives the listening socket, verifies the address and waits for the billing lease. During the pause new connections wait in the OS backlog. Loading a large catalog can extend this pause.
* The previous process stops accepting connections, flushes the writer and exports active reservations. The new process inherits those concurrency slots. Existing admitted requests can finish on the old process. Completed charges travel through a SQLite inbox. The transaction applies the charge and removes the message together.
* Idle Responses WebSockets receive 1012. An active turn can finish first. Clients must reconnect and may have to resend context. No automatic replay of partial output. A new turn on an old keep-alive connection can receive 503. RPM windows and circuit health are local to each process.
* Check `/health/ready`, `chats status` and the new PID. `/health/live` checks HTTP reachability only. If takeover fails, check the owner and readiness before restarting. Never run two independent writers. To roll back to a compatible binary use the same takeover procedure in reverse. A schema downgrade requires stopping and restoring a compatible backup.
* Only one explicit HTTP IP endpoint on Windows or Linux supports this path. Use an ordinary restart for separate Docker containers, different accounts, incompatible builds or other transports. An external ingress can switch ports, but it cannot authorize two active instances against one data directory.

## Local administration

Run commands in the server working directory or set CHATS_DATA. JSON results go to stdout. A read-only SQL query sees committed state. Flush first for a consistent check after asynchronous traffic. Restrict raw SQL output as it can contain secrets.

~~~sh
chats status
chats cache stats
chats billing flush
chats users list
chats users balance alice
chats users credit alice 1000000
chats keys list --user alice
chats channels list
chats channels disable 3
chats channels enable 3
chats sql --json "SELECT state,count(*) AS n FROM requests GROUP BY state"
chats reload
chats billing pending
chats billing reconcile
~~~

Credit uses signed integer micro-units. Verify the ledger before retrying a command whose response was lost. The server serializes configuration changes with admission and refreshes its snapshot. Reload refreshes database-backed state. It does not reread process settings. Perform direct database maintenance offline.

## Persistence and failure handling

Set `CHATS_BILLING__MODE` or `billing.mode` in nested JSON. All modes check the in-memory reservation before forwarding. The writer queues up to 8192 operations, batches up to 256 per transaction and rejects new admission with 503 when unhealthy or near saturation.

| Mode | Before upstream | Handler completion |
|---|---|---|
| async | Queue reservation | Queue settlement |
| balanced (default) | Queue reservation | Wait for settlement commit |
| durable | Wait for reservation commit | Wait for settlement commit |

Bytes can reach clients before handler completion, especially with streaming. A forced exit can lose queued operations. Durable mode leaves evidence of a started request but cannot recover missing upstream usage. After a crash, unowned active reservations become pending on startup. Unfinished handovers have a 35-minute grace period. Review upstream evidence before manual settlement. Monitor queue depth, oldest queued age, disk space, writer health and commit latency in the admin monitor or with `chats status`. Restore free space or write access before restarting a blocked writer. Keep periodic backups.

## Retention

Preview with `chats prune --usage 90 --hourly 365`. Append `--apply` to delete up to 16,384 eligible details per run in batches of 512 and remove expired global hourly totals. The hourly background task starts after one hour. Configure `usageRetentionDays` and `hourlyRetentionDays` before importing older history. The CLI uses the listed defaults unless flags are supplied. Ledger balances, daily totals, activity summaries and unresolved requests remain. Pruning removes receipt detail and detaches its ledger link. Rebuilding all summaries requires an unpruned backup. SQLite can reuse freed pages without shrinking its file.

The independent logs.db defaults to 7 days for normal events, 30 for errors and 3 for debug with a soft 2048 MiB limit. Use logRetentionDays, errorRetentionDays, debugRetentionDays and logMaxMiB. Avoid treating this diagnostic store as an accounting source.

## Service managers

From the deployment working directory set CHATS_DATA and run `chats service install`, then `chats service start`. Other actions are status, stop and uninstall. Stop before uninstalling. Use chats.json in that directory for persistent server options.

Linux installs a user unit under ~/.config/systemd/user. A running user systemd manager is required. Enable lingering separately if the service should run after logout. Windows requires an elevated installer and registers Chats under LocalService. Grant that identity read access to the deployment and exclusive write access to the data directory. Online control requires the same identity. Service registration points to one executable. For a supervised upgrade stop and update the registered deployment, or manage the replacement as a separate supervised process. Launching a replacement in a terminal does not transfer service-manager ownership.
