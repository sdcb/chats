# Gateway and Playground

ASP.NET Core Minimal APIs run under .NET 10 NativeAOT. Wire types use System.Text.Json source generation. Microsoft.Data.Sqlite.Core executes parameterized SQL over Sdcb.SQLite.Static 3.55.0 in published builds. Vite assets are embedded resources by default. Gateway and Playground migrations are independent. Each database has its own process-local writer semaphore to avoid SQLite busy-handler backoffs. Transactions never span an upstream call. Under saturation this favors predictable tail latency over the fastest possible individual writes.

## Identity

The first owner can use a setup secret until they set a password. Passwords use salted PBKDF2-SHA256 (600,000 iterations). Sessions last seven days, use HttpOnly SameSite=Strict cookies and are revoked on password change. Cookie writes and login require JSON and `X-Chats: 1`. Login is limited to 20 attempts per minute per connection IP. Behind a reverse proxy callers may share a limit.

Client keys are random 192-bit secrets stored as digests with a display prefix. They authorize inference only. Enabled users see their own keys, history and receipts. Administrators manage trusted destinations and prices. Management responses omit upstream credentials. The server keeps upstream secrets in retrievable form in the gateway database.

## Request path

| Resource | Behavior |
|---|---|
| GET /v1/models | Enabled, authorized, routable model names with supported protocols |
| POST /v1/chat/completions | Chat JSON or SSE |
| POST /v1/responses | Responses JSON or SSE |
| POST /v1/messages | Messages JSON or SSE, upstream x-api-key and anthropic-version |
| POST /v1/messages/count_tokens | Messages route, no charge |

The public model selects enabled bindings. Bindings inherit or narrow channel protocols. Priority sorts descending and weight randomizes ties. The proxy buffers at most 16 MiB of request data. It forwards the original bytes when model names match and rewrites the top-level model otherwise. Unknown fields survive. Only selected headers and the beta query parameter pass through. Redirects are disabled.

A channel can opt into one fallback before response commitment for refused connections, host-not-found, 429 or 503. After three consecutive failures a retry-enabled channel with a recent 429 or 5xx moves behind healthy candidates for 15 seconds. The idle deadline defaults to 120 seconds, with a 30 minute total budget. Client cancellation propagates. There is no replay after streaming starts.

The proxy relays upstream status, body, media type and Retry-After. Each inference receives an X-Request-Id. A bounded observer parses up to 1 MiB per SSE event or non-stream response. It never reserializes output. TTFT uses observed content deltas for streams and first body bytes for JSON. See [settlement](operations.md).

## Playground

React sends native inference requests using the current session. The separate `/api/conversations` API stores user-scoped conversations, ordered message parts, parent IDs, settings and a selected head in playground.db. Completed messages are immutable. Streaming drafts are checkpointed approximately every two seconds as chunks arrive. Regeneration creates siblings. Only the current path of completed messages enters the next request. Selecting a conversation fetches its tree again. Simultaneous edits can move the selected head, with the last write winning.

The browser renders text, GFM and selected highlighted code languages. Inspect keeps the first 262,144 response characters in memory. History and usage logs have separate lifetimes. The request ID links a message to a receipt. Deleting a conversation leaves accounting intact.
