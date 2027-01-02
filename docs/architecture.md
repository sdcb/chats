# Gateway and Playground

ASP.NET Core Minimal APIs run under .NET 10 NativeAOT. Wire types use System.Text.Json source generation. Microsoft.Data.Sqlite.Core executes parameterized SQL over Sdcb.SQLite.Static 3.55.0 in published builds. Vite assets are embedded resources by default. Gateway and Playground migrations are independent. Each database has its own process-local writer semaphore to avoid SQLite busy-handler backoffs. Transactions never span an upstream call. Under saturation this favors predictable tail latency over the fastest possible individual writes.

## Identity

The first owner can use a setup secret until they set a password. Passwords use salted PBKDF2-SHA256 (600,000 iterations). Sessions last seven days, use HttpOnly SameSite=Strict cookies and are revoked on password change. Cookie writes and login require JSON and `X-Chats: 1`. Login is limited to 20 attempts per minute per connection IP. Behind a reverse proxy callers may share a limit.

Client keys are random 192-bit secrets authenticated by digest. A separate AES-256-GCM copy of each new or imported key binds the owner and digest as associated data. Only the owner can manage or retrieve a key, including on administrator accounts. Deleted rows retain accounting links and lose the encrypted copy. Existing digest-only keys continue to work but cannot be recovered. They authorize inference only. Enabled users see their own keys, history and receipts. Administrators manage trusted destinations and prices. Management responses omit upstream credentials. The server keeps upstream secrets in retrievable form in the gateway database.

## Inference state

One billing owner holds a file lease per data directory. A snapshot indexes enabled key digests, grants, routes and policies. Mutable user wallets serialize reservation and charge changes for each user. API-key inference reads this state without foreground gateway SQL. Cookie sessions, management and model listings still use SQLite. The SQL counter measures Store commands in the marked API-key request context. Background accounting and diagnostics are excluded.

The ordered writer reuses prepared statements, combines wallet and budget updates, and keeps individual usage rows and ledger entries. Configuration changes pause admission, flush the queue and replace the snapshot. Size memory for both snapshots during a reload. Every active credential is indexed. The managed heap metric includes other allocations and uncollected objects.

Native takeover uses the Kestrel connection listener interface. Windows duplicates the listening socket for the connecting pipe process. Linux transfers the descriptor with SCM_RIGHTS. Established connections stay on the original Kestrel server. See [operator guidance](native-operations.md) for limits and recovery.

## Request path

| Resource | Behavior |
|---|---|
| GET /v1/models | Enabled, authorized, routable model names with supported protocols |
| POST /v1/chat/completions | Chat JSON or SSE |
| POST /v1/responses | Responses JSON or SSE |
| POST /v1/messages | Messages JSON or SSE, upstream x-api-key and anthropic-version |
| POST /v1/messages/count_tokens | Independent count capability, no charge |

The public model selects enabled bindings. Bindings inherit or narrow channel protocols. Priority sorts descending and weight randomizes ties. The proxy buffers at most 64 MiB by default (maxBodyMiB, 1–256), including after gzip or zstd decoding. It forwards the original bytes when model names match and rewrites the top-level model otherwise. Unknown fields survive. Only selected headers and the beta query parameter pass through. Redirects are disabled.

An HTTP request can try up to four candidates. Each hop requires opt-in and a refused connection, host-not-found, 429 or 503 before commitment. Requests with previous_response_id skip retries. Three consecutive 429 or 5xx results open a channel/protocol circuit for 15 seconds before a trial. The idle deadline defaults to 120 seconds, with a 30 minute total budget. Client cancellation propagates. There is no replay after streaming starts.

The proxy relays upstream status, body, media type and Retry-After. Each inference receives an X-Request-Id. A bounded observer parses up to 1 MiB per SSE event or non-stream response. It never reserializes output. TTFT uses observed content deltas for streams and first body bytes for JSON. See [settlement](operations.md).

POST /v1/responses/compact and GET /v1/responses (WebSocket upgrade) use compact and ws bindings respectively. The same channel can provide both and ordinary responses. Each response.create authenticates the key again, acquires admission and reserves funds. One active turn per socket. The first route pins the model, endpoint and credential. A terminal frame ends the lease. Idle sockets consume no generation slots. Clients must reconnect on transport failure. No automatic replay or conversion to HTTP occurs.

## Protocols and capabilities

Channel defaults describe Chat Completions, Responses and Messages. The management API accepts an exact capabilityList on channels and bindings. Legacy protocols strings also enable streaming for selected HTTP families and count for Messages. A nonempty binding can only restrict the channel and upstream model combination. The model list advertises base protocols separately from capabilities. A capability union across routes does not guarantee every combination. Admission selects one binding satisfying the whole request, then applies priority and weight.

Streaming requires the corresponding stream capability. Responses store=true, conversation and previous_response_id require stateful. Background is a manual request-routing flag only. The gateway does not implement asynchronous job retrieval. WebSocket and compact are independent operations in the Responses family, allowing dedicated channels without enabling HTTP generation. A socket continuation does not imply stored HTTP history. Count requires both messages and count. Parallel tools are informational.

Open **Protocol capabilities** inside the channel editor. Choose **Channel defaults** to set the baseline or select an upstream model to review its overrides alongside the defaults. Switching targets preserves edits until the channel is saved or discarded. The **Probe** shortcut opens the model view directly. In the binding editor, **Advanced · Protocol restrictions** can further narrow the effective capabilities. Leave the selection empty to inherit them. Discover IDs via GET /models, type one or choose a bound or previously reviewed model. Probe sends synthetic requests, including a stored Responses test, which may incur charges and leave test history at the provider. The WebSocket check exercises two turns on one connection. A successful stateful check demonstrates acceptance of a previous ID, not semantic retention. Probe results alone never change routing.

The server separates diagnostic labels from routing decisions. HTTP 405, 501 and recognized unsupported operation codes indicate no support. For an ambiguous HTTP 400 on a base Chat, Responses or Messages check, the server may try one alternate request within the original deadline. Only repeated evidence for the same rejected or missing field indicates incompatibility. A successful alternate request leaves the original check inconclusive. Saving an automatic rule enables confirmed support and disables unsupported or incompatible operations. Other failures preserve the applied value or channel default. Manual rules take precedence. Count tokens belongs to the Messages family in the UI and can be routed independently.

The UI and NativeAOT server share `src/web/src/capability-definitions.json` for ordering, parent dependencies and probe policies. Search capability IDs use existing storage. No database upgrade is required. A completed Responses web search or a Messages web result is evidence of Web Search. Hosted Tool Search must return the requested deferred tool. Messages probes use the regex variant and web search version 20250305. They do not certify every vendor revision or BM25. HTTP success without evidence remains inconclusive.

Declared search tools on Messages and Responses (including response.create) select routes with all requested capabilities. Client-executed Responses tool search is exempt. If no route matches, inherited bindings without an applied search decision or forced override may still pass through unverified search types. This compatibility fallback is not advertised in the catalog. Explicit binding restrictions and forced-off rules remain authoritative. Search calls are passed through unchanged.

Remote Compaction V2 (compact-v2) uses POST /responses with a final compaction_trigger input item. The HTTP probe sends a synthetic project handoff with store disabled and a 1024-token output budget. It requires completed status, usage and a compaction output item with nonempty encrypted_content. Incomplete output due to max_output_tokens is marked truncated even when a partial item exists. HTTP 502, 503, 504 or a connection failure before headers can trigger one retry within the same 35-second deadline. The probe does not replay the item. A generic success response is inconclusive. Both triggering and replaying compaction require this flag on the selected route, in addition to the transport capability. WebSockets reuse this flag. The probe does not exercise compaction over a socket. POST /responses/compact has its own compact permission.

Saving the channel commits completed observations and overrides together. Review the proposed changes before saving. Auto uses the last accepted observation, then the channel default. Force on/off overrides Auto. Unknown observations preserve accepted values. Endpoint or credential changes clear previous observations and overrides. Concurrent edits are checked against a revision. Probe and apply are scoped to the exact upstream model on one channel. The monitor's health checks and CLI diagnostic suite are separate from this review.

## Playground

React sends native inference requests using the current session. The separate `/api/conversations` API stores user-scoped conversations, ordered message parts, parent IDs, settings and a selected head in chats.db. Completed messages are immutable. Streaming drafts are checkpointed approximately every two seconds as chunks arrive. Regeneration creates siblings. Only the current path of completed messages enters the next request. Selecting a conversation fetches its tree again. Simultaneous edits can move the selected head, with the last write winning.

The browser renders text, GFM and selected highlighted code languages. Inspect keeps the first 262,144 response characters in memory. History and usage logs have separate lifetimes. The request ID links a message to a receipt. Deleting a conversation leaves accounting intact.

## Diagnostic isolation

Hourly usage aggregates are maintained transactionally by owner, key, model, channel and protocol. Personal queries enforce the caller ID in SQL. Only administrator requests with explicit global scope can select a different user. Log and ledger pagination use descending (created, id) cursors.

The gateway database owns reservations, settlements, billing usage, audit and current health state. Conversation trees live in chats.db. Runtime events, new upstream attempts and scheduler decisions use an independent SQLite writer in logs.db. A bounded in-memory window bridges the delay between admission and persistence for the live monitor and attempt lookup. Legacy gateway rows remain readable. Each response.create WebSocket turn has its own request ID. Attempt duration measures cumulative elapsed time up to the upstream response or failure. Inference duration covers the whole turn. Diagnostic loss cannot undo a ledger entry.
