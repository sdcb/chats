# New API → Chats v2

The importer targets a PostgreSQL source and a new SQLite gateway database. It is a separate .NET 10 utility. Npgsql and the import runtime stay outside the NativeAOT server. Start with a disposable, isolated copy of the source. Use a read-only account. Set CHATS_NEW_API_PG through a protected environment, never a command-line connection string. Treat the destination, staging directory and backups as sensitive.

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
dotnet build src/Chats.Migration -c Release
dotnet src/Chats.Migration/bin/Release/net10.0/chats-migrate.dll new-api --dry-run ./candidate plan.json
dotnet src/Chats.Migration/bin/Release/net10.0/chats-migrate.dll new-api --apply ./candidate plan.json
dotnet src/Chats.Migration/bin/Release/net10.0/chats-migrate.dll new-api --verify ./candidate plan.json
~~~

Each command opens its own repeatable-read, read-only transaction. Freeze writes and drain in-flight billing for a final import. Apply requires a nonexistent destination. It stages a fresh database, verifies it against the in-memory import, then renames the directory. Verify compares the mapped rows against a fresh snapshot, ignoring opening ledger timestamps. Run it **before** starting Chats, changing settings or logging in. Investigate differences and abandoned staging directories privately. Never rerun into an existing instance.

## Mapping and review

- The first active root becomes owner 1. Other IDs are mapped in imports. Supported roles are 1, 10 and 100. Review administrator access. Sign in with the existing username and password. Supported bcrypt and Argon2id hashes are upgraded to PBKDF2 on successful login with a password of at least 12 characters. Rotate shorter passwords.
- Client keys are stored as digests. Imported tokens accept the usual sk- prefix and a bare token. Verify expiry, enabled state, model restrictions, remaining key and user quotas and opening ledger totals. Deleted users and tokens are omitted. Orphan tokens are reported and skipped.
- Only the default group is supported. Active two-factor authentication, active subscriptions, unsupported hashes, multi-key channels and unsupported token restrictions block this import. With an explicit top-level "quarantineRestrictedKeys": true, keys carrying IP or non-default group restrictions are retained disabled and reported by ID. Recreate equivalent controls before issuing replacement keys. This option never enables restricted keys. Review all warnings. Channels with header or parameter overrides require maintenance mode. Reproduce those requirements separately before enabling. Inspect custom proxy settings, pricing, discounts, protocol compatibility and rate policies manually.
- Enabled abilities retain source model mappings, priority and positive weights. Zero weights become 1. Disabled bindings are omitted. Identical endpoints generate suggestions only. Verify credentials, price, mappings and protocols before combining channels. A shared pool can cover distinct channels.
- The opening balance replaces historical replay. Keep the original system for historical usage, invoices, audit, identity integrations and rollback. Recreate pool rules before routing traffic. Test a rollback on copies. After accepting new writes, reconcile deltas before changing the traffic owner again.

## Homepage

Full imports include SystemName, ServerAddress, HomePageContent and Footer. To review just the public fields from a local copy, set CHATS_NEW_API_PG as above and run this command in PowerShell 7.

~~~powershell
dotnet run --project src/Chats.Migration -c Release --no-build -- new-api --site | Set-Content -Encoding utf8 homepage.json
~~~

In Site settings choose Load JSON. Review the preview and select Publish. Keep this file private until you review the text and links. Check the base URL, especially when moving to a new domain. Missing fields fall back to Chats defaults.

The converter preserves Markdown and extracts the first HTML heading, introduction, section text and HTTP(S) links where possible. It drops scripts, forms, styles and embedded pages. It does not fetch external pages. Long text is trimmed to field limits. Full migration verifies the imported preferences, so verify before editing the site.
