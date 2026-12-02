# DeskRAG

[![CI](https://github.com/vikjsingh84/DeskRAG/actions/workflows/ci.yml/badge.svg)](https://github.com/vikjsingh84/DeskRAG/actions/workflows/ci.yml)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet)
![Svelte 5](https://img.shields.io/badge/Svelte-5-FF3E00?logo=svelte&logoColor=white)
![SQLite](https://img.shields.io/badge/SQLite-FTS5%20%2B%20vectors-003B57?logo=sqlite)
![Docker](https://img.shields.io/badge/Docker-ready-2496ED?logo=docker&logoColor=white)

**A grounded, role-aware customer-support assistant built with Retrieval-Augmented Generation.**

DeskRAG answers questions about the (fictional) **AeroHub Pro X1 Smart Router**. Its knowledge comes from product manuals, FAQs, internal playbooks and, most importantly, **resolved support tickets**. Every claim carries an inline citation you can inspect. If the knowledge base cannot answer, DeskRAG says so and hands off to a human instead of guessing.

| Layer | Stack |
| --- | --- |
| API | .NET 10 Minimal APIs · C# 14 · Microsoft.Extensions.AI (OpenAI-compatible endpoints) |
| Vector store | SQLite (`Microsoft.Data.Sqlite`): embeddings stored as BLOBs, FTS5 for exact identifiers, `TensorPrimitives.CosineSimilarity` |
| Documents | Web pages imported by URL (AngleSharp HTML extraction) · JSON bulk import · plain-text sample seed |
| UI | Svelte 5 (runes) · Vite · TypeScript · Tailwind CSS v4 · Lucide icons |
| Auth | JWT bearer: local accounts (PBKDF2 hashes) or any OpenID Connect issuer · sliding-window rate limits |
| Tests | xUnit v3 on Microsoft.Testing.Platform · `WebApplicationFactory` · fake chat and embedding clients · Vitest for the UI |

## Quick start

```bash
git clone https://github.com/vikjsingh84/DeskRAG.git
cd DeskRAG

# Point at any OpenAI-compatible server (chat + embeddings), then:
PRIVATE_MODEL=<chat-model-id> EMBEDDINGS_MODEL=<embedding-model-id> docker compose up --build
# open http://localhost:8080
```

To run the API and UI separately for development, see [Running locally](#running-locally).

## Contents

- [Highlights](#highlights)
- [Architecture](#architecture)
- [Running locally](#running-locally)
- [Configuring the model endpoints](#configuring-the-model-endpoints)
- [Importing a help center](#importing-a-help-center)
- [Tuning retrieval](#tuning-retrieval)
- [API reference](#api-reference)
- [Deploying](#deploying)
- [3-minute demo script](#3-minute-demo-script)
- [Project layout](#project-layout)
- [Notes and limitations](#notes-and-limitations)

---

## Highlights

1. **Multi-source retrieval.** Every chunk is tagged with its source type (`manual`, `faq`, `resolved_ticket`, `internal_policy`). Answers that draw on support history show an emerald **Resolved Ticket #TK-4092** badge and a "Learned from support history" banner.
2. **Inline citations and the Source Inspector.** The model must cite `[n]` for every claim. Clicking a citation opens the inspector, which shows the title, source badge, section or ticket ID, a link to the original article, and the retrieved passage highlighted in place on the full section.
3. **Strict "I don't know" with human handoff.**
   - When no chunk in the caller's scope reaches `Rag:MinSimilarityScore`, the **LLM is never called**.
   - The UI shows an *Escalate to Human Agent* card. **Create Support Ticket** persists an escalation (`ESC-1001`, …) to SQLite.
   - The model's own `INSUFFICIENT_CONTEXT` decline, partial answers and uncited answers also trigger handoff.
4. **Add pages by URL.**
   - Paste a web address into the sidebar, choose its access tier and source type, and the page is fetched, stripped of navigation and page chrome, split into sections at its headings, chunked, embedded and searchable within seconds. No retraining is involved.
   - Adding a URL that is already in the knowledge base updates it (staff only); unchanged pages are left alone.
   - Only public addresses are fetched: loopback, private-network and link-local hosts are refused for every connection, including redirects (`Rag:AllowPrivateNetworkUrls` lifts this for an intranet wiki).
5. **Role-based access control enforced in SQL.** The role filter is a `WHERE access_role IN (…)` clause that runs **before** similarity scoring, so restricted chunks are never scored, never sent to the model, and never cited.

   | Role | Can retrieve |
   | --- | --- |
   | Customer | `public` |
   | Support Agent | `public`, `support_agent` |
   | HR / Admin | `public`, `support_agent`, `hr_admin` |

   - The role comes from the signed-in identity (a JWT claim), never from a client-supplied header. Anonymous visitors are customers.
   - Restricted document titles are redacted in the sidebar for roles that cannot see them.
   - Pages added by customers wait in a review queue; a support agent or admin approves them before they become searchable.
6. **No model details in the product.** The UI and the API never show which model or endpoint answered, latency, token counts or retrieval scores. One chat endpoint is configured server-side (`AiProviders:ChatMode`), errors reach users as generic `assistant_*` problems, and the full details go to the server log and the staff-only health probe.
7. **Bundled embeddings server.** The Windows build can ship an OpenAI-compatible embeddings server and its model file next to the executable. DeskRAG starts it with the app, waits until it is healthy, restarts it if it exits, and makes sure it never outlives the app.

Also: answers **stream** token by token with a Stop button, conversation history is kept **server-side** per identity, and every error shows a trace id that matches the server logs.

---

## Architecture

```mermaid
flowchart LR
    subgraph UI["Svelte 5 frontend (Vite :5173)"]
        Role["Role switcher<br/>sign-in → bearer token"]
        Chat["Chat + citations"]
        Inspector["Source Inspector"]
        Upload["Add a page from a URL"]
    end

    subgraph API[".NET 10 Minimal API (:5080)"]
        ChatEp["POST /api/chat/stream<br/>(NDJSON)"]
        DocEp["POST /api/documents/import-url<br/>GET /api/documents<br/>approve / reject"]
        EscEp["POST /api/escalations"]
        Health["GET /api/health"]
        Retrieval["RetrievalService<br/>1. SQL role filter<br/>2. FTS5 identifier match<br/>3. Cosine similarity"]
        Gate{"Top score ≥<br/>MinSimilarityScore?"}
        Rag["RagChatService<br/>grounded prompt + citation parser"]
        Ingest["WebPageImporter → IngestionService<br/>fetch → extract sections → chunk → embed"]
        Resolver["ChatClientResolver<br/>keyed IChatClient"]
    end

    subgraph Store["SQLite (deskrag.db)"]
        Docs[("documents / pages")]
        Chunks[("chunks + embedding BLOBs")]
        Fts[("chunks_fts (FTS5)")]
        Esc[("support_escalations")]
        Conv[("conversations / audit_log")]
    end

    subgraph Models["OpenAI-compatible endpoints"]
        Frontier["frontier<br/>cloud endpoint"]
        Private["private<br/>local / private-network endpoint"]
        Embed["embeddings<br/>(optionally bundled and run by DeskRAG)"]
    end

    Chat --> ChatEp --> Retrieval
    Retrieval --> Chunks & Fts
    Retrieval --> Embed
    Retrieval --> Gate
    Gate -- no --> Handoff["Decline + handoff<br/>(LLM not called)"]
    Gate -- yes --> Rag --> Resolver
    Rag --> Conv
    Resolver -- "AiProviders:ChatMode" --> Frontier & Private
    Upload --> DocEp --> Ingest --> Docs & Chunks
    Ingest --> Embed
    Handoff -.-> EscEp --> Esc
    Inspector -.-> DocEp
```

### Request lifecycle (`POST /api/chat/stream`)

1. The bearer token resolves to an identity and role scope. No token means `public`; an invalid or expired token returns `401 session_expired`, and the UI drops back to Customer.
2. The question is embedded with the optional query prefix.
3. SQLite returns only chunks whose `access_role` is in scope and that were embedded with the current model.
4. Identifiers in the question (`TK-4092`, `E-217`, …) are matched exactly through FTS5. Exact matches are **pinned first**, because embedding models represent arbitrary codes poorly.
5. Cosine similarity ranks the remaining candidates. Anything below the threshold is dropped.
6. If nothing passes, DeskRAG returns a decline, the closest near-miss passages and `requiresHandoff: true`, **without an LLM call**.
7. Otherwise the configured chat client (`AiProviders:ChatMode`) receives a grounded system prompt with numbered sources, the last few turns of this caller's server-side conversation and the question.
8. The answer streams as NDJSON events: `meta` (conversation id and sources), `delta` (text), then `done` with the verified answer. Reasoning blocks and the decline token are never streamed.
9. `AnswerParser` strips `<think>` blocks, removes out-of-range citations, and detects declines, partial answers and uncited answers. The UI shows the citations only from the final `done` event.

---

## Running locally

### Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- Node.js 22+ (for Vite 8)
- At least one OpenAI-compatible model endpoint (see [Configuring the model endpoints](#configuring-the-model-endpoints))

### 1. Start the API

```bash
cd backend/DeskRAG.Api
dotnet run            # http://localhost:5080  (GET / redirects to /api/health)
```

In Development, the role switcher uses one-click demo sign-in (`Auth:DemoLogin`). `appsettings.Development.json` is currently set up for the uCollect help-center demo: seeding is off, and the product name and starter questions come from its `Assistant` section. Load the articles with the importer (see [Importing a help center](#importing-a-help-center)).

To use the bundled AeroHub sample instead, set `Storage:SeedOnStartup` to `true`, remove the `Assistant` section and delete `deskrag.db`. On first start DeskRAG then seeds the following as plain-text sections, through the same pipeline that URL imports use:

- **AeroHub Pro X1 User Manual** (public, 6 sections)
- **AeroHub Pro X1 FAQ** (public)
- **Support Escalation Playbook** (support agents, internal policy)
- **Employee Hardware & Discount Policy** (HR/Admin, internal policy)
- **10 resolved tickets** from `Seed/resolved_tickets.json` (public)

> If the embeddings endpoint is offline at startup, the API still starts. Chunks are stored without vectors and embedded automatically on the first question once the endpoint is reachable. Changing the embedding model triggers a re-embed in the same way.

### 2. Start the frontend

```bash
cd frontend
npm install
npm run dev           # http://localhost:5173, proxies /api → http://localhost:5080
```

Set `DESKRAG_API_URL` to point the Vite proxy at a different API address.

### 3. Verify

```bash
dotnet build
dotnet test           # 82 tests: RBAC, auth, streaming, review queue, rate limits, handoff, URL import, migrations
cd frontend && npm run check && npm test && npm run build
```

The tests use fake chat and embedding clients plus a temporary SQLite file, so they need no model server.

---

## Configuring the model endpoints

DeskRAG talks to **OpenAI-compatible endpoints only**: any server that implements `/v1/chat/completions`, `/v1/embeddings` and `/v1/models`. No vendor or product is assumed. There are two chat slots with the same protocol; `AiProviders:ChatMode` picks the one that answers. Users never see which.

| Setting | Keyed client | Use |
| --- | --- | --- |
| `AiProviders:ChatMode` | | `frontier` or `private`. Empty picks Frontier when its `BaseUrl`, `Model` and `ApiKey` are all set, otherwise Private. |
| `AiProviders:Frontier` | `"frontier"` | An OpenAI-compatible endpoint in the cloud |
| `AiProviders:Private` | `"private"` | An OpenAI-compatible endpoint on your machine or private network |
| `AiProviders:Embeddings` | `IEmbeddingGenerator` | Used for ingestion and for every query. Left empty, it points at the bundled embeddings server when `EmbeddingServer:Enabled` is true. |

Each slot accepts `BaseUrl` (ending in `/v1`), `ApiKey`, `Model`, `Temperature`, `MaxOutputTokens`, `TimeoutSeconds`, `MaxRetries` and `TreatAsLocal`. The embeddings slot also accepts `QueryPrefix`, `DocumentPrefix` and `BatchSize`. Set `Model` to an id that `GET {BaseUrl}/models` returns.

All defaults are blank except a `http://localhost:8000/v1` placeholder for the private slots. Fill them in via `appsettings.Development.json`, environment variables (`AiProviders__Private__Model`) or user-secrets:

```jsonc
// appsettings.Development.json
"AiProviders": {
  "Frontier":   { "BaseUrl": "https://<cloud-endpoint>/v1", "Model": "<chat-model-id>" },
  "Private":    { "BaseUrl": "http://localhost:8000/v1",     "Model": "<chat-model-id>" },
  "Embeddings": { "BaseUrl": "http://localhost:8000/v1",     "Model": "<embedding-model-id>" }
}
```

Keep keys out of source control:

```bash
cd backend/DeskRAG.Api
dotnet user-secrets set "AiProviders:Frontier:ApiKey" "<key>"
```

### Other behaviour

- **Missing settings:** if the active slot's `BaseUrl` or `Model` is empty, nothing is called; users get a generic `assistant_unavailable` problem and the log names the missing setting.
- **Embedding prefixes:** if your embedding model was trained with task prefixes, set `QueryPrefix` / `DocumentPrefix`. Changing them, or the model, re-embeds the knowledge base on the next question.

### Checking connectivity

As staff, `GET /api/health?probe=true` calls `/models` on each endpoint (with a 3 s timeout) and reports reachability, models and hosts. When the chat endpoint fails, users get an RFC 7807 problem with only a generic `code` and a `traceId`; the server log has the full cause under the same trace id. The UI offers **Retry**.

---

## Importing a help center

`tools/helpscout-import/import.mjs` loads a public help center (Help Scout Docs layout) into the knowledge base. It uses the Node standard library only (Node 20+).

```bash
# 1. Look at the site first: page counts, click depth, URL patterns, categories
node tools/helpscout-import/import.mjs --site https://ucollect.helpscoutdocs.com --report

# 2. Scrape to a dataset without touching DeskRAG
node tools/helpscout-import/import.mjs --site https://ucollect.helpscoutdocs.com --dry-run

# 3. Import the dataset (the API must be running; demo sign-in shown, or pass --token / --username)
node tools/helpscout-import/import.mjs --from tools/helpscout-import/output/ucollect.helpscoutdocs.com.json   --demo-role support_agent --prune --site https://ucollect.helpscoutdocs.com
```

The importer works as follows:

- **Discovery.** It reads `sitemap.xml` (and any sitemap named in `robots.txt`), then walks the home, collection and category pages to find pages the sitemap misses, map each article to its category and measure click depth. It only follows links on the site's own host and never leaves it.
- **Politeness.** Requests are sequential and `--delay` ms apart (default 1000). Network errors, `429` and `5xx` responses are retried with exponential backoff, and `Retry-After` is honoured. `robots.txt` disallow rules are respected, and `--max-pages` caps the run.
- **Extraction.** From each article it keeps the title, canonical URL, category, breadcrumb, last-updated date and the `#fullArticle` body. Navigation, sidebar, footer, scripts, images, embeds, rating widgets and the print link are dropped. Lists, sub-headings and tables are kept as plain text.
- **Deduplication.** Articles are deduplicated by canonical URL and by identical body text.
- **Format.** Each article becomes one document, and each `<h2>` section becomes one of its pages; text before the first heading becomes "Overview". Citations show `Article title · Section`, and the Source Inspector links to the original article. The category is added to the first section so questions phrased by area still match.
- **Ingestion.** Documents are sent to `POST /api/documents/import` in batches of 25, then chunked and embedded like a page added by URL. Re-running is idempotent: unchanged articles are skipped, edited ones are replaced in place, and `--prune` removes articles that have disappeared from the site.

The dataset (`tools/helpscout-import/output/<host>.json`) keeps the site report, every article with its metadata and sections, and any fetch failures. Imported articles are ordinary added pages, so staff can delete them from the knowledge-base panel. To add or refresh a single article later, paste its URL into **Add a page from a URL**.

## Tuning retrieval

| Setting | Default | Notes |
| --- | --- | --- |
| `Rag:MinSimilarityScore` | `0.35` | The handoff gate. Score ranges differ per embedding model. Raise it for stricter grounding, lower it if real questions are being declined. |
| `Rag:TopK` | `5` | Maximum number of passages sent to the model. |
| `Rag:ChunkSize` / `ChunkOverlap` | `900` / `150` | Characters. Chunks break at paragraph, then sentence, then word boundaries. |
| `Rag:MaxHistoryMessages` | `6` | Prior turns included for follow-up questions (citations stripped). |
| `Rag:MaxPageMegabytes` | `5` | Largest web page a URL import downloads. |
| `Rag:FetchTimeoutSeconds` | `20` | How long a URL import may take to fetch the page. |
| `Rag:AllowPrivateNetworkUrls` | `false` | Allow URL imports from loopback and private-network hosts. |

Thresholds differ between embedding models. Scores are not shown in the UI or API; calibrate with a few in-scope and out-of-scope questions, with `Logging:LogLevel:DeskRAG.Api.Rag` set to `Debug` so the server log shows the top similarity for each question.

---

## API reference

Send `Authorization: Bearer <token>` for staff calls. Without a token the caller is a customer (`public`). Errors are RFC 7807 ProblemDetails with a `code` and a `traceId`.

| Method | Path | Description |
| --- | --- | --- |
| `GET` | `/api/config` | Product name and starter questions (`Assistant` settings). |
| `GET` | `/api/auth/config` | Which sign-in methods are enabled (password, demo, external issuer). |
| `POST` | `/api/auth/login` | `{ username, password }` → `{ accessToken, expiresAt, user }`. Rate limited. |
| `POST` | `/api/auth/demo` | `{ role }` → session. Only when `Auth:DemoLogin` is true. |
| `GET` | `/api/auth/me` | The current identity and role. |
| `POST` | `/api/chat/stream` | `{ question, conversationId? }` → NDJSON events `meta`, `delta`, `done`, `error`. Rate limited (`429` + `Retry-After`). |
| `POST` | `/api/chat` | Same request, single JSON answer. |
| `GET` | `/api/documents` | Knowledge base list with accessible, total and awaiting-review counts. Restricted titles are redacted; pending pages are shown to staff only. |
| `POST` | `/api/documents/import-url` | `{ url, accessRole, sourceType }` → `{ documentId, title, sourceUrl, pageCount, chunkCount, outcome, status, note }`. `outcome` is `created`, `updated` or `unchanged`; customer imports return `status: "pending"`. `403` above the caller's tier, `409` when a customer adds a page that already exists, `422` when the page cannot be fetched or has no text. |
| `POST` | `/api/documents/import` | Staff: `{ documents: [{ title, sourceUrl, sourceType, accessRole, sections: [{ heading, text }] }] }`, at most 25 per request. Published immediately. Keyed by `sourceUrl`: re-importing reports `unchanged`, or `updated` when the content changed. |
| `POST` | `/api/documents/{id}/approve` · `/reject` | Staff review of pending pages, within their tier. |
| `DELETE` | `/api/documents/{id}` | Staff remove added pages (seeded documents are protected). |
| `GET` | `/api/documents/chunks/{id}/context` | Full page text plus chunk offsets for highlighting. `404` outside the caller's scope. |
| `POST` | `/api/escalations` | Creates a support ticket (`201`, `ESC-xxxx`). Rate limited. |
| `GET` | `/api/escalations` | Staff only. Contact emails are masked except for HR / Admin. |
| `DELETE` | `/api/escalations/{ticketId}` | HR / Admin: erase a ticket and its contact details. |
| `GET` | `/api/audit` | HR / Admin: sign-ins, imports, reviews, deletions, erasures. |
| `GET` | `/api/health[?probe=true]` | `{ status }` for everyone. Staff also see endpoint reachability, models, hosts, probe errors, counts and RAG settings. |
| `GET` | `/api/health/live` · `/ready` | Liveness and readiness (database migrated) probes. |

---

## Deploying

### Container

```bash
docker compose up --build        # http://localhost:8080
```

The image builds the frontend, publishes the API and serves both from one process. Data (`deskrag.db` and the generated token signing key) lives on the `/data` volume. Set the `AiProviders__*` variables in `docker-compose.yml` (or a `.env` file) to your OpenAI-compatible endpoints; a model server on the host is reachable as `http://host.docker.internal:<port>/v1`.

The compose file enables demo sign-in and seeding for a quick start. For a real deployment remove `Auth__DemoLogin`, configure accounts, and put a TLS-terminating proxy in front.

### Single-file server (Windows or Linux, no runtime needed)

```powershell
./publish.ps1 -Database deploy/ucollect.db      # writes Publish/win-x64 and Publish/linux-x64
```

Each folder is the whole app: a self-contained `DeskRAG` executable with the web UI embedded, `appsettings.json` (from `deploy/appsettings.json`), `README.txt` (setup, Windows service and systemd instructions) and `data/deskrag.db`. `deploy/ucollect.db` is the imported uCollect help center; omit `-Database` to start with an empty knowledge base. Other targets: `-Runtimes linux-arm64,win-arm64`.

**Bundled embeddings server (Windows).** Put an OpenAI-compatible embeddings server and its model file in `embedding-server/` and `publish.ps1` copies the folder next to `DeskRAG.exe`. On start DeskRAG launches the server on loopback and points `AiProviders:Embeddings` at it. The `EmbeddingServer` section of `deploy/appsettings.json` holds the executable and model paths, port, model alias and extra arguments. Pass `-EmbeddingServer ''` to leave it out. If something already answers on the configured port, DeskRAG uses it instead of starting another.

### Production checklist

| Setting | Why |
| --- | --- |
| `Auth:Users` | Local staff accounts: `{ "Username", "DisplayName", "Role", "PasswordHash" }`. Create a hash with `dotnet run -- hash-password "<password>"` (single-file server: `DeskRAG hash-password "<password>"`). |
| `Auth:Authority` | Alternatively, accept tokens from an OpenID Connect issuer; `Auth:RoleClaim` names the claim carrying `support_agent` or `hr_admin`. |
| `Auth:SigningKey` | 32+ characters, shared by all instances. If unset, a random key is generated once and stored next to the database. |
| `Auth:DemoLogin` | `false` (the default outside Development). |
| `Hosting:TrustForwardedHeaders` | `true` behind a reverse proxy, so rate limits see client addresses and HTTPS is detected. |
| `Hosting:EnforceHttps` | HSTS and HTTPS redirection outside Development (default `true`). |
| `RateLimits:*` | Per-client limits for chat, page imports (`UploadsPerTenMinutes`), escalations and sign-ins. |
| `Governance:UploadsRequiringReview` | Roles whose added pages need approval (default `["public"]`). |
| `Governance:*RetentionDays` | Escalations 90, conversations 30, audit log 365 days; `0` keeps forever. Purged hourly. |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | Exports traces and metrics (HTTP, model calls with token usage, retrieval, ingestion) over OTLP. |

Schema changes are applied as numbered migrations on startup (`schema_migrations`). `/api/health/ready` reports `503` until they finish.

CI (`.github/workflows/ci.yml`) builds and tests the API, type-checks, tests and builds the frontend, and builds the container image.

---

## 3-minute demo script

**Setup:** API and frontend running with the AeroHub sample seeded, the inspector open, role **Customer**.

| Time | Feature | Do this | Point out |
| --- | --- | --- | --- |
| 0:00 | **1 · Multi-source** | Click the starter *"My factory reset button stopped working after updating to firmware v3.4…"* and watch it stream (the red Stop button cancels it). | The emerald **Resolved Ticket #TK-4092** badge and the "Learned from support history" banner. The manual says to hold Reset for 10 s, but v3.4.0 added Secure Admin Lock. The fix (hold **WPS + Reset for 15 s while powering on**) exists only in a closed ticket. |
| 0:30 | **2 · Citations** | Click the `[1]` chip in the answer. | The inspector shows the ticket ID and the passage highlighted in its full ticket text. |
| 0:50 | **5 · RBAC** | As **Customer**, click *"What is the employee discount…"* | Declined: the HR policy is never scored for this role, and the sidebar shows lock icons and `12 / 14 accessible`. |
| 1:10 | **5 · RBAC** | Click **HR / Admin** in the role switcher (demo sign-in issues a real token) and ask again. | It is answered with a 40% discount and an amber **Internal Policy** badge. Same question, different scope, enforced in SQL. |
| 1:35 | **3 · Handoff** | As **Customer**, click the lasagna prompt. | "I don't know, and I won't guess." The model was never called. |
| 1:50 | **3 · Handoff** | Click **Create Support Ticket**. | Toast and **ESC-1001** saved to `support_escalations`. |
| 2:05 | **4 · Add by URL** | As **Support Agent**, paste the URL of a public help article into **Add a page from a URL**, tier **Customer**. | "Added … N sections". Ask about something only that page contains; it is cited immediately, with a link back to the article. Adding the same URL again reports "Already up to date". (A customer's submission would instead show **Submitted for review** until an agent clicks ✓.) |
| 2:40 | **6 · No model details** | Point at the answer and the top bar. | No model name, latency or scores anywhere in the product; those stay in the server log and the staff health probe. |

> Tip: for the URL step, pick an article with an unusual fact, so the audience can see that the answer could only have come from the new page.

---

## Project layout

```
DeskRAG.sln
global.json                      # Microsoft.Testing.Platform runner for `dotnet test`
backend/
  DeskRAG.Api/
    Ai/                          # keyed chat clients, embeddings, bundled embeddings server host, error mapping
    Auth/                        # JWT issuing and validation, caller resolution, password hashing
    Data/                        # SQLite migrations, repositories, retention, vector BLOB helpers
    Endpoints/                   # Minimal API route groups, rate limits, ProblemDetails handler
    Ingestion/                   # URL import (fetch + HTML extraction), chunker, ingestion, embedding backfill
    Options/                     # strongly typed configuration
    Rag/                         # retrieval, grounded prompt, answer parser, chat orchestration
    Seed/                        # sample seed content (plain-text sections), resolved_tickets.json
  DeskRAG.Tests/                 # integration + unit tests with fake AI clients
embedding-server/                # optional: embeddings server + model file shipped beside the Windows build
frontend/
  src/lib/api.ts                 # typed client, bearer token, NDJSON stream reader
  src/lib/state/app.svelte.ts    # shared runes state (session, streaming chat, inspector)
  src/lib/**/*.test.ts           # Vitest unit tests
  src/lib/components/            # TopBar, Sidebar, ChatPane, SourceInspector, …
tools/
  helpscout-import/import.mjs    # help-center scraper and importer (standard library only)
  helpscout-import/output/       # scraped datasets
```

## Notes and limitations

- **Demo sign-in is for demos.** `Auth:DemoLogin` hands out staff tokens without a password; it is on only in Development and in the sample compose file.
- **Calibrate the threshold per embedding model.** `Rag:MinSimilarityScore` (0.35) suits the seed content with common small embedding models; ask a few in-scope and out-of-scope questions and adjust using the top similarity in the server's Debug log.
- **Brute-force vector search.** Scanning every in-scope vector is fast for thousands of chunks. For larger corpora, swap `ChunkRepository` for `sqlite-vec` or a dedicated vector database; the retrieval contract does not change.
- **URL import reads the HTML it is served.** Pages that build their content with JavaScript, sit behind a sign-in, or are larger than `Rag:MaxPageMegabytes` cannot be imported (`422`). Use the help-center importer or `POST /api/documents/import` for those.
- **Public addresses only by default.** URL imports refuse loopback, private-network and link-local hosts on every connection, including redirects. Enable `Rag:AllowPrivateNetworkUrls` only on a server whose network you trust.
- Seed data, product and company are fictional.

## Contributing

Issues and pull requests are welcome. Before opening a PR, run the checks CI runs:

```bash
dotnet build && dotnet test
cd frontend && npm ci && npm run check && npm test && npm run build
```

## License

No license has been chosen yet. Until one is added, all rights are reserved by the author.
