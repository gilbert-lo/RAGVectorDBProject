# WebAPI — .NET backend for the RAG pipeline

ASP.NET Core (.NET 10) API that the Vue frontend calls at `/api/*`.

## One-time setup: secrets

Secrets never go in `appsettings.json`. For local development use User Secrets
(stored in `%APPDATA%\Microsoft\UserSecrets\`, outside the repo):

```powershell
cd WebAPI
dotnet user-secrets set "OpenAI:ApiKey"   "sk-..."
dotnet user-secrets set "Chroma:ApiKey"   "ck-..."
dotnet user-secrets set "Chroma:TenantId" "your-tenant-id"
# optional overrides: Chroma:Database (default Development), Chroma:CollectionName (default knowledge-base)
```

In production (IIS or Docker) set environment variables instead, using `__` for `:`
(e.g. `OpenAI__ApiKey`, `Chroma__ApiKey`, `Chroma__TenantId`). See [DEPLOYMENT.md](../DEPLOYMENT.md).

## Run (development)

```powershell
# terminal 1 — API on http://localhost:5080
cd WebAPI
dotnet run

# terminal 2 — Vite on http://localhost:5173 (proxies /api to the API)
cd VueApp
npm run dev
```

Check http://localhost:5080/api/health: it should report `"status":"ok"`.

## Tests

From the repo root (uses `RAGVectorDB.slnx`):
```powershell
dotnet test
```

## Endpoints

| Method | Route                                 | Purpose                                                                 |
|--------|---------------------------------------|-------------------------------------------------------------------------|
| GET    | `/api/health`                         | OpenAI configured? Chroma reachable with server creds? Collection exists? |
| POST   | `/api/documents`                      | Multipart upload (`files`) → parse → `{ sessionId, documents[], files[] }` |
| POST   | `/api/sessions/{id}/chunks/preview`   | `{ chunkSize, chunkOverlap }` → total + first 5 chunks                  |
| POST   | `/api/sessions/{id}/chunks`           | Same, and keeps all chunks in the session for embedding                 |
| POST   | `/api/collection/ingest`              | `{ sessionId, mode: "replace" \| "append" }` → Server-Sent Events: `progress`, then `done` or `error` |
| GET    | `/api/collection`                     | `{ name, exists, count, sources[] }`                                    |
| DELETE | `/api/collection/sources?source=x`    | Remove one document's vectors                                           |
| DELETE | `/api/collection`                     | Remove the whole collection                                             |
| POST   | `/api/query`                          | `{ question, k, history? }` → `{ answer, standaloneQuestion, context[] }` (hybrid semantic + keyword) |

`replace` = "Rebuild Collection" (old collection deleted when embedding starts).
`append` = "Add Documents" (a re-uploaded file replaces its old vectors).
Only one ingest/delete runs at a time; a concurrent one gets `409`.

**Conversations:** `history` is the earlier turns, oldest first: `[{ "role": "user"|"assistant", "content": "…" }]`.
The API stays stateless (the browser sends the turns). When history is present, the follow-up is first
rewritten into a standalone question with `OpenAI:FastModel` (gpt-4o-mini). That question is used for search
and returned as `standaloneQuestion`, and the turns go into the answer prompt. Only the last
`Rag:MaxHistoryMessages` (6) are used. Set it to 0 to turn conversation memory off.

Upload sessions live in memory (`IMemoryCache`, 60-minute sliding expiry). If one expires
or the API restarts, the UI asks the user to load their documents again.

## Trying ingestion without touching the real knowledge base

Point the API at a scratch collection, test Rebuild / Add / Remove freely, then switch back:

```powershell
cd WebAPI
dotnet user-secrets set "Chroma:CollectionName" "knowledge-base-test"
# ...restart the API, test in the UI...
dotnet user-secrets remove "Chroma:CollectionName"   # back to knowledge-base
```
