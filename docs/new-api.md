# New API → Chats v2

[中文指南](new-api.zh.md)

Use an isolated SQLite backup or read-only PostgreSQL copy. The destination is a fresh SQLite gateway database. MySQL, usage history and incremental synchronization are outside this release. Keep source, plans, staging directories and backups private.

Run `chats migrate --help` offline. Release binaries fetch the matching NativeAOT tool from the same GitHub tag, verify its embedded SHA256 before execution and cache it under `~/.chats/tools`. For disconnected systems set `CHATS_MIGRATE_PATH` to the absolute path of the matching release tool or place it next to Chats as `chats-migrate` (`.exe` on Windows). On Unix grant the tool owner execute permission. Use `chats migrate --offline new-api ...` to prohibit downloads. Unpaired development and Docker builds require an explicitly trusted path and check only the version. Use the official paired CLI for migration.

## Inspect a copy

~~~sh
chats migrate new-api --sqlite backup.db --analyze
chats migrate new-api --sqlite backup.db --generate-plan plan.json
~~~

Create the SQLite backup with the SQLite backup API or .backup, including all committed WAL changes. For PostgreSQL omit `--sqlite backup.db` throughout and set `CHATS_NEW_API_PG` in a protected environment. Never pass a connection string on the command line.

Analysis checks required columns, counts and common blockers. A nonzero exit signals a failure or a blocker. Generation refuses to overwrite a file and may still write a draft for schema-compatible sources with blockers. Review the report. Fill in missing quota scale, currency, protocols and every -1 price. Routes default to maintenance. Review upstream URLs before enabling. Source ratios and group discounts do not uniquely determine the target prices. Dry-run also validates actual data, password formats and monetary precision.

## Plan

Save a local plan.json. The channel keys are source IDs. The default base URL appends /v1, so supply baseUrl explicitly when the source already includes it. Enter prices as integer millionths of a currency unit per million tokens. Specify all four prices even if zero. Confirm quotaPerUnit against the source. The importer rejects fractional micro-units and checks an explicit QuotaPerUnit option when present.

~~~json
{
  "quotaPerUnit": 500000,
  "currency": "$",
  "prices": {
    "example": {"input": 1000000, "output": 4000000, "read": 20000, "write": 1000000}
  },
  "channels": {
    "1": {"protocols": ["chat", "responses", "ws", "compact", "messages"], "retry": false},
    "2": {"protocols": ["messages"], "maintenance": true, "baseUrl": "https://example.invalid/v1"}
  }
}
~~~

~~~sh
chats migrate new-api --sqlite backup.db --dry-run ./candidate plan.json
chats migrate new-api --sqlite backup.db --apply ./candidate plan.json
chats migrate new-api --sqlite backup.db --verify ./candidate plan.json
~~~

Each command opens a separate read-only snapshot. Freeze writes and drain in-flight billing for a final import. Apply requires a nonexistent destination. It stages a fresh database, verifies it against the in-memory import, then renames the directory. Verify compares the mapped rows against a fresh snapshot, ignoring opening ledger timestamps. Run it **before** starting Chats, changing settings or logging in. Investigate differences and abandoned staging directories privately. Never rerun into an existing instance.

## Mapping and review

- The first active root becomes owner 1. Other IDs are mapped in imports. Supported roles are 1, 10 and 100. Review administrator access. Sign in with the existing username and password. Supported bcrypt and Argon2id hashes (Argon2id v19, m=19456, t=2, p=1, 16-byte salt and 32-byte output) are upgraded to PBKDF2 on successful login with a password of at least 12 characters. Rotate shorter passwords.
- Client keys are stored as digests. Imported tokens accept the usual sk- prefix and a bare token. Verify expiry, enabled state, model restrictions, remaining key and user quotas and opening ledger totals. Deleted users and tokens are omitted. Orphan tokens are reported and skipped.
- Only the default group is supported. Active two-factor authentication, active subscriptions, unsupported hashes, multi-key channels and unsupported token restrictions block this import. With an explicit top-level "quarantineRestrictedKeys": true, keys carrying IP or non-default group restrictions are retained disabled and reported by ID. Recreate equivalent controls before issuing replacement keys. This option never enables restricted keys. Review all warnings. Channels with header or parameter overrides require maintenance mode. Reproduce those requirements separately before enabling. Inspect custom proxy settings, pricing, discounts, protocol compatibility and rate policies manually.
- Enabled abilities retain source model mappings, priority and positive weights. Zero weights become 1. Disabled bindings are omitted. Identical endpoints generate suggestions only. Verify credentials, price, mappings and protocols before combining channels. A shared pool can cover distinct channels.
- The opening balance replaces historical replay. Keep the original system for historical usage, invoices, audit, identity integrations and rollback. Recreate pool rules before routing traffic. Test a rollback on copies. After accepting new writes, reconcile deltas before changing the traffic owner again.

## Homepage

Full imports include SystemName, ServerAddress, HomePageContent and Footer. To review just the public fields from a local copy, set CHATS_NEW_API_PG as above and run this command in PowerShell 7.

~~~powershell
chats migrate new-api --site | Set-Content -Encoding utf8 homepage.json
~~~

In Site settings choose Load JSON. Review the preview and select Publish. Keep this file private until you review the text and links. Check the base URL, especially when moving to a new domain. Missing fields fall back to Chats defaults.

The converter preserves Markdown and extracts the first HTML heading, introduction, section text and HTTP(S) links where possible. It drops scripts, forms, styles and embedded pages. It does not fetch external pages. Long text is trimmed to field limits. Full migration verifies the imported preferences, so verify before editing the site.
