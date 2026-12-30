# Product direction

Chats v2 is an AI gateway with a practical multimodal Playground.

## Step 0 · implemented

- NativeAOT, SQLite migrations, embedded or external Vite UI, English and Chinese, dark mode.
- Trusted administrator, client accounts, one-time API key display, logical models, priority channel bindings.
- Chat Completions and model listing, text Playground, usage logs, simple prices, account balances, adjustment ledger, hourly summaries.
- Local-only test upstream, online backup and diagnostics.

## P0 · before production

- User sign-in, authorization boundaries, safe first-run onboarding and credential management.
- Reliable accounting, reservations, reconciliation, missing usage policy and billing tests under failure.
- Channel health, bounded failover before response commitment, explicit retry policy and auditability.
- Native Responses and Messages endpoints with per-channel capabilities. Preserve protocol-specific options.
- Finish management UX, configuration validation, operational logging and load tests.

## P1 · Playground and operations

- **Branching conversations.** Stable message IDs, parent links, edit and fork, branch navigation. Keep message history independent of billable HTTP requests.
- **MCP.** Explicit server permissions, structured tool calls and results linked by ID, parallel calls and a visible execution history.
- Ordered multimodal content blocks, images, attachments and side-by-side model comparison.
- Runtime branding and homepage customization, dynamic fair concurrency and operator CLI expansion.
- Best-effort v1 import with dry runs, error reports and tests on SQL Server, SQLite and PostgreSQL sources. SQLite remains the v2 runtime database.

## Later

Files API and upstream file reuse, a separate image generation workspace with jobs and output history. A general-purpose autonomous agent harness is outside the current scope.
