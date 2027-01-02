# Chats v2

A self-hosted AI gateway with a branching Playground. One native executable per platform includes the Vite UI and SQLite. The browser uses the same inference endpoints as your API clients.

**[2.0.0-alpha.3](https://github.com/sdcb/chats/releases/tag/v2.0.0-alpha.3)** · [中文入门](docs/quickstart.zh.md) · [Architecture](docs/architecture.md) · [Operations](docs/operations.md) · [Tests](docs/testing.md) · [Roadmap](docs/roadmap.md)

This branch is independent of [Chats 1.x](https://github.com/sdcb/chats/tree/main). Start with a separate data directory. Evaluate accounting and failover against your own upstream contract before handling real balances.

Use `chats logs -f` or the administrator’s [Runtime logs](docs/operations.md#runtime-logs) page to trace requests. Billing and audit records remain independent of diagnostic retention.

The public homepage at / shows your brand, API base URL and Markdown guide. Sign in and open **Site settings** to preview changes, choose a site-wide accent and publish. The main icon stays fixed. [New API imports include the homepage](docs/new-api.md#homepage).

One channel can serve HTTP, SSE and Responses WebSockets. Discover models and [probe capabilities](docs/architecture.md#protocols-and-capabilities) before saving a channel. Watch individual checks finish, stop a batch or retry one operation. [Run the New API wizard](docs/new-api.md) with `chats migrate` or start with an empty directory.

**Alpha 5 development.** [Native operations](docs/native-operations.md) covers same-port takeover on Windows and Linux, service registration, memory-backed admission, batched accounting, retention and local operator commands.

**Personal workspace (v2 branch).** Overview, usage logs, statistics and ledger open on your own data. Administrators can explicitly select all users. The public [model catalog](docs/operations.md#public-model-catalog) shows descriptions, protocol capabilities and pricing. Back up your data and the [workspace encryption key](docs/operations.md#storage-backup-and-rollback) before changing builds. The alpha.3 release predates these changes.

## First run

Download the matching ZIP from a successful [v2 CI run](https://github.com/sdcb/chats/actions/workflows/v2.yml?query=branch%3Av2). Extract it and run the executable (use `chmod +x chats` on Unix if necessary). No .NET, Node or separate SQLite installation is required for a published build.

~~~sh
chats serve --urls http://127.0.0.1:5000
~~~

Server logs default to text. Use `chats serve --log-format json` for structured logs.

1. Open http://127.0.0.1:5000 and sign in as `Admin` with the value from `./data/admin.key`. Set a password under **My account**. This retires the setup key. Sign in again.
2. Add a trusted **channel**. Include the version prefix in its base URL, such as `https://api.openai.com/v1`. Automatic routing works without probes. Set explicit bans or a binding allowlist for strict protocol isolation.
3. Add a public **model**, for example `coding`. Bind it to the channel with the upstream model ID. An empty user allowlist permits every enabled account.
4. Try **Playground**. Editing a prompt or regenerating an answer creates a branch. Use Inspect to compare the request with the raw response and copy a cURL example.
5. Create a separate API key per client. Manage, copy, disable or delete your own keys from **API keys**. Credit prepaid users before sending paid traffic.

~~~sh
curl http://127.0.0.1:5000/v1/chat/completions \
  -H "Authorization: Bearer $CHATS_API_KEY" -H "Content-Type: application/json" \
  -d '{"model":"coding","messages":[{"role":"user","content":"Hello"}],"stream":true,"stream_options":{"include_usage":true}}'
~~~

## Build

Use .NET 10 SDK, Node 24 and [NativeAOT prerequisites](https://learn.microsoft.com/dotnet/core/deploying/native-aot/#prerequisites). Run at the repository root on the target OS. Replace `linux-x64` with `linux-arm64`, `osx-arm64` or `win-x64` as appropriate.

~~~sh
dotnet eng/Build.cs publish linux-x64
dotnet eng/Build.cs test linux-x64
~~~

Run `dotnet test` after publishing for the current platform. [Test instructions](docs/testing.md) cover Chromium, PostgreSQL, external assets and the loopback load test.

Publish runs `npm ci` and Vite and writes `artifacts/<rid>.zip`. For external assets use `dotnet publish src/Chats -c Release -r linux-x64 -p:EmbedFrontend=false -o artifacts/external` and keep `wwwroot` next to the binary. The unbundled development build uses system SQLite.
