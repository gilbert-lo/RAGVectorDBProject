# RAG Knowledge Base

A retrieval-augmented generation (RAG) app for asking questions about your own documents.
Upload PDF, DOCX or TXT files. The app splits them into chunks, embeds them into a Qdrant
vector database, and answers questions with GPT-4o, citing the source documents.

- **Frontend:** Vue 3, Pinia, Vue Router, Tailwind CSS (Vite)
- **Backend:** ASP.NET Core Web API on .NET 10
- **AI and storage:** OpenAI (`text-embedding-3-large`, `gpt-4o`) and Qdrant (Qdrant Cloud or self-hosted)

## How it works

The app walks through five stages:

| Stage | What happens | Where |
|-------|--------------|-------|
| 1. Load | Files are uploaded and their text is extracted (PDF per page, DOCX, TXT) | API |
| 2. Chunk | Text is split into overlapping chunks (adjustable size and overlap, with a preview) | API |
| 3. Embed | Chunks are embedded with OpenAI and stored in Qdrant, with live progress | API |
| 4. Chain | Retrieval is configured (number of chunks per question) | API |
| 5. Query | Hybrid search (semantic + keyword) retrieves chunks, and GPT-4o answers from them | API |

You can also skip stages 1–3 and **use the existing knowledge base**, remove individual
documents or add new ones, or rebuild the collection from scratch.

```
Browser (Vue app)  ──/api──▶  ASP.NET Core API  ──▶  OpenAI (embeddings + chat)
                                     │
                                     └──────────▶  Qdrant (vectors)
```

The API serves both `/api/*` and the built Vue app (same origin), so a deployment is a single
site. **API keys live only on the server.** The browser never sees them.

## Project structure

```
├── VueApp/                     Vue frontend (package.json, vite.config.js)
│   └── src/
│       ├── views/              One page per pipeline stage + dashboard
│       ├── components/         Reusable UI (document cards, chunk preview, answers…)
│       ├── composables/        Stage logic; each calls the API
│       ├── services/apiClient.js  Typed client for the API (incl. progress streaming)
│       ├── stores/             Pinia store: pipeline state, server status
│       └── router/
├── WebAPI/                     ASP.NET Core API (WebAPI.csproj)
│   ├── Endpoints/              HTTP endpoints (health, upload, chunk, ingest, query, delete)
│   ├── Ingestion/              Document parsing, text splitter, sessions, embedding pipeline
│   ├── Services/               Hybrid retriever, conversational RAG, OpenAI clients
│   ├── VectorStore/            IVectorStore abstraction and shared models
│   ├── Qdrant/                 Typed client for the Qdrant REST API
│   ├── Options/                Settings (OpenAI, Qdrant, ingestion limits)
│   ├── Errors/                 Exceptions → readable error responses
│   └── README.md               API details and endpoint reference
├── WebAPI.Tests/               xUnit tests (incl. end-to-end API flow)
├── RAGVectorDB.slnx            Solution for the .NET projects
├── deploy/install-iis.ps1      Installs/updates the app as an IIS site
├── Dockerfile                  Single image: builds Vue + API
├── docker-compose.yml          Runs the image with keys from ragapi.env
├── ragapi.env.example          Template for the Docker secrets file
├── sample-docs/                Example documents to try the app with
└── DEPLOYMENT.md               IIS, Docker and production notes
```

## Getting started

**Prerequisites:** .NET 10 SDK, Node.js 20+, an OpenAI API key and a Qdrant cluster
(a free Qdrant Cloud cluster works; the collection is created automatically on first ingest).

```powershell
# 1. Configure the API's secrets (stored outside the repo)
cd WebAPI
dotnet user-secrets set "OpenAI:ApiKey"   "sk-..."
dotnet user-secrets set "Qdrant:Url"      "https://<cluster-id>.<region>.cloud.qdrant.io:6333"
dotnet user-secrets set "Qdrant:ApiKey"   "..."

# 2. Start the API (http://localhost:5080)
dotnet run

# 3. In a second terminal: install and start the frontend (http://localhost:5173)
cd VueApp
npm install
npm run dev
```

Open http://localhost:5173. The dashboard's **Server Status** card shows whether OpenAI and
Qdrant are configured. Try it with the files in `sample-docs/`.

Run the backend tests with `dotnet test` from the repo root (uses `RAGVectorDB.slnx`).
In Visual Studio, open `RAGVectorDB.slnx`.

## Deployment

`dotnet publish WebAPI -c Release -o publish` builds the API **and** the Vue app into
one folder, ready for IIS. A Dockerfile is included as well. See [DEPLOYMENT.md](DEPLOYMENT.md).

## Configuration

Settings live in [WebAPI/appsettings.json](WebAPI/appsettings.json) (no secrets).
Override them with user-secrets in development, or with environment variables in production
(`__` for `:`, e.g. `OpenAI__ApiKey`). Useful ones:

| Setting | Default | Purpose |
|---------|---------|---------|
| `Qdrant:CollectionName` | `knowledge-base` | Collection to use (created on first ingest) |
| `Qdrant:VectorSize` | `3072` | Must match `OpenAI:EmbeddingModel` (used when creating the collection) |
| `Ingestion:MaxUploadMegabytes` | `30` | Upload size limit |
| `Rag:DefaultK` | `8` | Chunks retrieved per question |
| `Rag:CustomInstructions` | *(empty)* | Extra rules added to the answer prompt |
| `Demo:Enabled` | `false` | Public read-only demo: no uploads/changes, rate-limited questions, cheaper model |

## Knowledge-base profile

After documents are added or removed, the API asks `gpt-4o-mini` to summarise them into a short
**profile**: a description, key terms and suggested questions. It is stored next to the Qdrant collection,
so every app instance pointed at that collection uses it. The profile tailors the answer prompt, and
replaces the generic "Try asking" suggestions on the Query page. Each retrieved excerpt is also labelled
with its source (`[document, page]`), so answers cite documents accurately.

## Public demo mode

Set `Demo__Enabled=true` on a public deployment. The API then blocks every upload, change and
delete (403), limits questions per visitor and per day (429 with a friendly message), and answers
with `Demo:AnswerModel` (gpt-4o-mini). The UI turns into a simple "just ask" page. Prepare the
documents locally, point the public site at the same collection, and see [DEPLOYMENT.md](DEPLOYMENT.md#public-demo).
