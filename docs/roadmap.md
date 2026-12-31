# Product direction

Chats is a self-hosted AI gateway and a practical Playground. Keep model routing independent of provider SDKs. Give browsers, editors and automation the same native inference surface. Keep conversation data separate from metering.

## P0 · alpha

The [implementation record](progress.md) covers the single-instance foundation. Production cutover is separate from the isolated P0.23 rehearsal. Before production, validate upstream contracts and usage reports, exercise long-running traffic and recovery, and choose backup and log retention policies.

## P1 · extend the Playground

- Preserve branching conversations while adding ordered multimodal content, attachments and side-by-side comparisons.
- Add MCP with explicit server permissions, structured tool calls and results linked by ID, parallel calls and visible execution history.
- Explore a browser-driven event loop and a sandboxed just-bash workspace per conversation. Keep credentialed actions on a trusted backend.
- Add runtime branding and customizable homepages.
- Provide best-effort v1 import with dry runs, reports and fixtures for SQLite, SQL Server and PostgreSQL sources. SQLite remains the v2 runtime store.

## Later

Files API and upstream file reuse for repeated images, plus a dedicated image generation workspace with jobs and output history. A general-purpose autonomous agent harness remains outside the core gateway.
