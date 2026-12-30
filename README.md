# Chats v2

A self-hosted AI gateway with a built-in Playground. One native executable, one SQLite database, and an optional external web directory.

**Alpha · Step 0.** This orphan branch is independent of the [1.x release line](https://github.com/sdcb/chats/tree/main). Use a fresh data directory. Do not point it at v1 or rely on this build for production billing.

[中文入门](docs/quickstart.zh.md) · [Architecture](docs/architecture.md) · [Roadmap](docs/roadmap.md)

## Run

A published Windows x64 binary uses the system SQLite library. On Linux x64 install the SQLite shared library, e.g. `libsqlite3-0` on Ubuntu 24.04. No .NET or Node runtime is required on the target machine.

```sh
chats serve --urls http://127.0.0.1:5000
```

Open http://127.0.0.1:5000 and sign in with the administrator key in `./data/admin.key`. The server prints its location, never its value. Running `chats` without arguments starts the same service. Set `CHATS_DATA` to select another data directory. To manage the admin key externally, supply `CHATS_ADMIN_KEY` with at least 24 non-whitespace characters from a random generator.

1. Add a trusted OpenAI-compatible **channel**. Include the version prefix in the base URL, e.g. `https://api.openai.com/v1`.
2. Create a **model** with a public name such as `coding`. Prices are USD per million input and output tokens.
3. Bind the model to the channel with the upstream model ID. Highest enabled priority wins.
4. Try the model in **Playground**. Create a separate **API key** for each client. A newly created prepaid user needs credit first.

```sh
curl http://127.0.0.1:5000/v1/models -H "Authorization: Bearer $CHATS_API_KEY"
curl -N http://127.0.0.1:5000/v1/chat/completions \
  -H "Authorization: Bearer $CHATS_API_KEY" -H 'Content-Type: application/json' \
  -d '{"model":"coding","messages":[{"role":"user","content":"Hello"}],"stream":true,"stream_options":{"include_usage":true}}'
```

## Build

Requires .NET 10 SDK, Node.js 24 and the [NativeAOT prerequisites](https://learn.microsoft.com/dotnet/core/deploying/native-aot/#prerequisites). Publish on the target OS. The publish target runs `npm ci` and `npm run build` automatically.

```sh
# Embedded. Distribute just chats.exe (Windows) or chats (Linux).
dotnet publish src/Chats -c Release -r win-x64 -p:EmbedFrontend=true -o artifacts/embedded

# External. Ship the executable together with its wwwroot directory.
dotnet publish src/Chats -c Release -r win-x64 -o artifacts/external
```

For Linux use `-r linux-x64`. To reuse an existing `src/web/dist`, add `-p:BuildFrontend=false`. Keep the two output directories separate. Compiler symbols can be archived separately.

```sh
docker build -t chats:v2 .
docker run --rm -p 127.0.0.1:5000:5000 -v chats-v2-data:/data chats:v2
```

The image targets Linux x64 and runs as UID 1654. If using a host directory, give that user write access. Protect the data volume. Only expose it to trusted operators.

## Develop and test

```sh
dotnet run --project src/Chats
# In a second terminal
npm --prefix src/web ci
npm --prefix src/web run dev
```

Vite proxies `/api`, `/v1` and `/health` to port 5000. The dashboard defaults to the browser's language and supports English and simplified Chinese.

```sh
python tests/smoke.py artifacts/embedded/chats.exe
python tests/smoke.py artifacts/external/chats.exe --external
python -m pip install playwright
python -m playwright install chromium
python tests/browser.py artifacts/embedded/chats.exe
```

Tests use a temporary database and a local HTTP upstream. No model credentials or GPUs are needed.

## Operate

| Command | Effect |
| --- | --- |
| `chats --version` | Print the build version |
| `chats doctor` | Check schema, balance reconciliation and foreign keys. Count successful requests with unreported usage. Outputs JSON. |
| `chats db migrate` | Apply pending v2 migrations. Also runs at startup. |
| `chats db backup ./snapshot.db` | Create and verify an online SQLite backup. Refuses to overwrite a file. |

Store the administrator key separately. The database includes upstream credentials and must be protected as a secret. To restore, stop all writers, place the snapshot as `chats.db` in a fresh data directory, restore the key separately and run `chats doctor` before starting. Never replace a live database or reuse stale WAL files.

## Limits

Only the administrator can log into the dashboard. Client accounts are API principals. The Playground keeps text history in the current page. There is no automatic retry, quota reservation, or hard spending ceiling. Only complete reported usage on successful requests is billed. A missing usage block, a JSON response above 1 MiB, or an individual SSE line above 1 MiB can leave a request unbilled. Request bodies are limited to 16 MiB. Use a trusted network, TLS reverse proxy and private database directory. See the [architecture notes](docs/architecture.md) before testing with real credentials.

Apache-2.0 · [License](LICENSE)
