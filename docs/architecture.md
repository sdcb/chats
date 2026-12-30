# Architecture decisions

## Scope

The gateway owns authentication, model routing, streaming and usage accounting. The Playground is a first-party client. A provider is not a required entity. A logical model can bind to multiple channels, and each channel can serve multiple models. Protocol support belongs to the channel. The only implemented protocol in Step 0 is OpenAI Chat Completions.

## HTTP

ASP.NET Core Minimal API on .NET 10 with explicit request delegates and source-generated JSON contracts. The web API and client API have separate keys. A client key is stored as a SHA-256 digest of an independently generated 192-bit random value. The administrator key is supplied by the environment or a local file. Administrative access is trusted to choose upstream URLs. The overview projects an allowlist and does not include the upstream secret or client key digests.

The proxy parses the input JSON and writes the selected upstream model name. Unknown JSON fields survive, but whitespace and encoding can change. It constructs new upstream headers and credentials. Redirects and automatic cookies are disabled. The upstream status, content type, Retry-After and body are propagated. No retry is attempted once a channel is selected. The cancellation token links the client disconnect and a 30-minute total deadline.

Responses are copied incrementally. A bounded observer reads the JSON object or each OpenAI-style SSE data line. Multi-line SSE events are outside the observer contract. The 1 MiB cap applies to observation, not forwarding. For streams TTFT measures the first content, reasoning or tool delta. For non-streaming requests it approximates time to the first response byte. Unknown token counts remain null. Neither message bodies nor complete upstream responses are usage log fields.

## SQLite

A local file with foreign keys, WAL, a five-second busy timeout and a schema version table. New migrations run under a write transaction. Unknown nonempty databases are rejected. Keep WAL on local storage. Same-host blue/green upgrades require migrations readable by both binaries. Never mount this file across machines.

Accounts contain their current balance. Credits and debits append a ledger entry with the resulting balance. The usage record, any debit and the UTC hourly aggregate commit together. Rows use integer milliseconds, UTC Unix seconds and integer micro-USD. Price snapshots are taken when routing the request. A normal dashboard query fetches up to 24 hourly rows, 50 requests and 50 ledger entries alongside configuration. Full reconciliation is a deliberate CLI operation.

The alpha does not reserve budget. Delivery and final settlement are separate operations. A crash between them can leave an upstream call unaccounted for. No cache-specific pricing, tiering or replay protection for administrative adjustments yet.

## Distribution

The two modes use identical Vite output. The default executable loads a sibling wwwroot folder. EmbedFrontend includes Vite output as assembly resources. AOT needs no managed runtime on the host. SQLite remains an OS dependency. Hashed assets are immutable for a year. HTML is revalidated. API paths never fall through to the SPA.

The single-container build has separate frontend, .NET build and Linux runtime stages. Publish workflows only produce CI artifacts. They do not touch deployments, releases, DNS or the v1 branch.
