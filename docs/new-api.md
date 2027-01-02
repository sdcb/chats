# Import New API into Chats

[中文指南](new-api.zh.md)

Run `chats migrate` from your working directory. The optional `new-api` subcommand selects the same wizard.

1. Press Enter for PostgreSQL and paste an Npgsql connection string such as `Host=localhost;Port=5432;Database=newapi;Username=newapi;Password=...`. Input is hidden in a terminal. Choose 2 for a consistent SQLite backup file. MySQL is unsupported.
2. Review the destination, counts, opening balance and warnings. Type `y` to import or press Enter to cancel. The tool checks SQLite integrity, foreign keys and imported rows before installing the result.
3. Run the printed start command. Sign in with the original administrator account. Review balances, prices, channel capabilities and public content before routing traffic.

The source snapshot is read-only. Rehearse with a copy and a fresh directory. For cutover, pause source writes and wait for outstanding requests to settle. Later changes will not be synchronized.

## Automation

Inject `CHATS_NEW_API_PG` through the process environment for PostgreSQL. For SQLite, use the following example.

~~~sh
export CHATS_NEW_API_SQLITE=/backups/new-api.db
export CHATS_DATA=./imported
export CHATS_MIGRATE_NON_INTERACTIVE=1
chats migrate
~~~

Setting only a source still prompts for confirmation. Choose one source variable. An explicit `--sqlite FILE` overrides both. Keep the source outside the destination. Destination precedence is `--data DIR`, `CHATS_DATA`, data in the working directory's chats.json, then ./data.

`--non-interactive` also enables unattended mode. Success writes a JSON report to stdout. Prompts and diagnostics go to stderr. Exit codes are 0 for success, 1 for cancellation or failure and 2 for argument errors. Clear temporary variables after use.

## Replacement and recovery

Each import creates an independent instance. Stop the existing instance first. Interactive replacement requires typing `OVERWRITE`. Unattended replacement requires `--overwrite` or `CHATS_MIGRATE_OVERWRITE=1`. Unrecognized directories and symbolic links are rejected.

After staging and verification the entire previous directory moves to a sibling named `<directory>.backup-<timestamp>-<suffix>`, including conversations, logs, keys and snapshots. Protect both directories as sensitive data. To restore, stop Chats, preserve the new directory and point the previous executable at the backup. Reconcile any intervening writes.

## What transfers

- Accounts, supported bcrypt and Argon2id hashes, opening balances and API keys. One usable root is required. Users with MFA, active subscriptions, non-default groups, unknown roles or unsupported hashes are disabled. Unsupported IP or group restrictions disable keys. Orphaned and malformed keys are skipped.
- The importer reads general_setting.quota_display_type and general_setting.custom_currency_symbol. USD and CNY display as $ and ¥. Custom symbols are preserved when valid. Token mode and invalid custom symbols use ¤. No exchange rate is applied.
- QuotaPerUnit defaults to 500000 per billing unit. Balances must be exactly representable in micro-units. When logs are available, the wizard streams usage and error rows (types 2 and 5) in batches. It preserves source IDs, tokens, recognized cache metadata and original charges. Deleted keys retain historical references only. Request counts, tokens, costs, charge links and account balances are reconciled.
- Successful top-ups with explicit credit quotas, redemptions and consumption feed the historical ledger. An opening adjustment reconciles these events to the current balance without charging again. Historical running balances marked ≈ are estimates. Raw HTTP statuses, error bodies, ambiguous credits and separate logging databases are excluded.
- Back up workspace.key or the external CHATS_MASTER_KEY after import. See [recovery instructions](operations.md#storage-backup-and-rollback).
- Channels, active default-group bindings, upstream aliases, priorities and weights. Fixed fees, token ratios and single linear tier expressions are supported. Models with uncertain prices are disabled. Check cache prices and group multipliers.
- Types 1, 62 and 63 start with Chat Completions and streaming. Type 14 starts with Messages, streaming and token counting. Unknown types, multiple keys and request overrides are disabled pending review. Other capabilities are automatic. Use binding allowlists or explicit bans when strict isolation is needed.

## Homepage

Brand, public address, homepage and footer are imported automatically. HTML is converted to Markdown where possible. Review links and public content since layout and interactive elements are omitted.

## Offline use

`chats migrate --help` works without downloading anything. Release builds fetch the paired tool on demand and verify SHA256. For offline use, place the matching tool beside Chats as `chats-migrate` (Windows `chats-migrate.exe`) or set `CHATS_MIGRATE_PATH` to its absolute path. Run `chats migrate --offline`.

## Account roles

New API imports preserve User (1), Admin (10) and Root (100). Users have personal access. Admins can monitor global usage, configure models and trusted upstreams, and manage ordinary users and their balances. Only Root can change site settings and branding, read system diagnostics or manage privileged accounts. The primary owner (local ID 1) is reserved. Operators cannot change their own role.

Upgrading an existing Chats database assigns Root to the primary owner and Admin to other former administrators. The old flag did not record additional owners. Sign in as the primary owner and restore any additional Root roles under Users after checking the source accounts. Match by username because imports remap IDs. Editing a user invalidates their sessions.
