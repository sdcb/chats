# 2.0.0-alpha.3

| Milestone | Implemented |
|---|---|
| P0.1 | NativeAOT, static SQLite, Vite embedded or external, native matrix and container checks |
| P0.2 | Independent gateway and Playground databases, WAL, checksummed upgrades, diagnostics, snapshots and restore tests |
| P0.3 | Bootstrap, sign-in, session revocation, role boundaries, client key lifecycle and audit |
| P0.4 | Logical models, user allowlists, protocol-aware bindings, priority, weights, price and cost configuration |
| P0.5 | Native Chat Completions, Responses, Messages, count_tokens and models, JSON and SSE, opt-in fallback |
| P0.6 | Holds, snapshots, fractional carry, ledger, hourly and daily aggregates, pending settlement and reconciliation |
| P0.7 | Five concurrency scopes, fair share, shadow decisions, 429 feedback, channel health and operator console |
| P0.8 | Account-synced text conversations, edit and fork, regenerate, stop, Markdown, request inspector and receipts |
| P0.9 | Shared lifecycle for HTTP and WebSocket turns |
| P0.10 | Native Responses WebSockets, continuation, cancellation and per-turn billing |
| P0.11 | gzip and zstd input, compact, configurable request limits |
| P0.12 | Channel switches, bounded HTTP failover, protocol circuits and health checks |
| P0.13 | Shared pools, queue bounds, fair admission, user caps and RPM |
| P0.14 | Key budgets and model restrictions, currency, missing usage policy and evidence |
| P0.15 | [SQLite and PostgreSQL New API import](new-api.md), interactive and unattended modes, automatic verification |
| P0.16 | Operator and CLI protocol probes, attempt history and queue monitoring |
| P0.17 | Latency statistics, filtered logs, scheduled paired snapshots and diagnostic retention |
| P0.18 | Protocol families, channel defaults and model-specific capability rules, one development baseline per database |
| P0.19 | Model discovery, explicit probes, changes preview and revision-checked apply |
| P0.20 | Request-specific routing, binding restrictions and advertised capabilities |
| P0.21 | Compact desktop layout, blue-violet themes and tabular model management |
| P0.22 | Tabbed operations, configuration drawers and per-model capability review |
| P0.23 | Isolated import rehearsal, restricted key quarantine and native client acceptance with loopback upstreams |
| P0.24 | Outside click and Escape with unsaved change protection |
| P0.25 | Inline discovery, multi-model review and save before binding |
| P0.26 | Streaming checks, cancellation and transactional review |
| P0.27 | Independent Remote Compaction V2 probe and routing |
| P0.28 | Resizable drawers with per-editor width memory and maximize |
| P0.29 | Separate protocol and status colors |
| P0.30 | System, light and dark appearance, seven accents and compact desktop layout |

## Personal workspace

The v2 branch includes owner-only key management, a model catalog, personal and administrator views for spend, logs, rollups and ledger entries, CSV export and New API history reconciliation. See [migration](new-api.md) and [backup requirements](operations.md#storage-backup-and-rollback).

## Site identity

Administrators can preview and publish a branded homepage, SVG icon, currency display and a shared accent. Visitors retain theme and language preferences. The New API importer automatically includes site settings.

[Verification](testing.md) · [Operating limits](operations.md) · [Next steps](roadmap.md)

## Runtime diagnostics

Added an isolated SQLite journal, compact and structured console logs, filterable CLI, JSONL export, latency and pressure summaries and a bilingual admin viewer. See [operations](operations.md#runtime-logs).
