# aspnet-postgres-ai — Agent Control System

`aspnet-postgres-ai` is an ASP.NET Core (net10.0) Web API backed by **PostgreSQL**,
with an Angular 21 single-page frontend. It is a functional port of the
Python/FastAPI and NestJS reference apps and shares the same `dzservice` database
schema, so all backends can run against the same data.

The backend is defined by `aspnet-postgres-ai.csproj` (opened through
`aspnet-postgres-ai.slnx`); sample API requests live in
`aspnet-postgres-ai.http`.

## Stack

| Part     | Technology                                             |
|----------|--------------------------------------------------------|
| Backend  | ASP.NET Core 10, EF Core 10, Npgsql provider, JWT        |
| Database | PostgreSQL (existing schema: users, devices, roles, roledevices, events) |
| AI       | OpenAI-compatible LLM (NVIDIA NIM / OpenRouter), Tavily web search, YOLOv8 traffic detection |
| Parsing  | CsvHelper-style manual CSV/TSV reader, ExcelDataReader (xls/xlsx), System.Text.Json, AngleSharp (HTML), XML |
| Frontend | Angular 21 (standalone components, signals), Bootstrap 5, Chart.js, echarts, Leaflet |

## Project layout

```
ai/traffic_detect.py     YOLOv8 bridge invoked by /api/ai/traffic/cars
Controllers/             Auth, Users, Roles, Devices, Events, News, Ai, Logs
Services/                LlmService, AiSearchService, AiSummaryService,
                         DataAnalysisService, TrafficService, NewsService,
                         EventsBroadcaster, LogFileStore, DailyFileLoggerProvider
Middleware/              ApiIoLoggingMiddleware (one API I/O log line per request)
Models/                  EF entities, DbContext, DTOs
Helpers/                 Password hashing, seeding
frontend/                Angular 21 SPA (proxies /api to :5099 in development;
                         pages include /logs for the live Logs viewer)
logs/                    Dated backend log files (<YYYY-MM-DD>.log, git-ignored)
```

## Prerequisites

- .NET SDK 10
- Node.js 20+ and npm
- PostgreSQL 14+ running on `localhost:5432`
- The `dzservice` database (the API creates its `events` table and seeds starter
  data automatically; existing users/devices/roles are preserved)
- Outbound internet access for the BR.de news feed, Tavily search and the LLM
- *Optional, for traffic detection:* Python 3.10+ with `ultralytics`,
  `opencv-python` and `requests`, plus a YOLOv8 weights file (`yolov8n.pt`)

## Configuration

`appsettings.json` holds the non-secret defaults:

```json
"ConnectionStrings": {
  "DefaultConnection": "Host=localhost;Port=5432;Database=dzservice;Username=postgres;Password=123456"
},
"JwtSettings": { "SecretKey": "...", "Issuer": "lin.com", "Audience": "lin.ocm" }
```

Local secrets are kept in **`appsettings.Development.json`** (git-ignored), which
ASP.NET Core loads automatically in the Development environment:

| Key                  | Purpose                                                        |
|----------------------|----------------------------------------------------------------|
| `LLM_API_KEY`        | API key for the OpenAI-compatible provider                     |
| `LLM_BASE_URL`       | Base URL, e.g. `https://integrate.api.nvidia.com/v1` or `https://openrouter.ai/api/v1` (default) |
| `LLM_BASE_MODEL`     | Model name, e.g. `minimaxai/minimax-m3.1-flash`                |
| `LLM_DISABLE_THINKING` | `true` (default for NIM and OpenRouter hosts) disables reasoning: NIM gets `chat_template_kwargs.thinking = false`, OpenRouter gets `reasoning.enabled = false`, so reasoning models answer several times faster instead of burning the whole output budget |
| `LLM_MAX_TOKENS`     | Optional output token cap per request (default `4096`); prevents providers from reserving the full context window |
| `TAVILY_API_KEY`     | Tavily web-search key used by `/api/ai/search`                 |
| `PYTHON_PATH`        | Python executable for YOLO detection (default `python`)        |
| `YOLO_MODEL_PATH`    | Path to `yolov8n.pt` (auto-detected in the repo, `ai/`, or `D:\PY\fastapi-postgres-ai`) |

Every value can be overridden with environment variables (double underscores for
nested keys), e.g.:

```powershell
$env:ConnectionStrings__DefaultConnection = "Host=localhost;Port=5432;Database=dzservice;Username=postgres;Password=123456"
$env:LLM_API_KEY = "nvapi-..."
$env:TAVILY_API_KEY = "tvly-..."
```

Passwords are stored with **bcrypt**, matching the Python reference app, and the
API also accepts the older `PBKDF2 salt:hash` and plaintext values.

## Run the backend

```powershell
dotnet run --project aspnet-postgres-ai.csproj
```

The development profile listens on `http://localhost:5099` (Swagger at
`/swagger`). On first start the API:

1. Calls `EnsureCreated` (no-op when tables already exist).
2. Creates the `events` table if missing.
3. Seeds roles, sample cameras and the `admin` user when the tables are empty.

Default login: **admin / admin123**

## Run the frontend

```powershell
cd frontend
npm install
npm start
```

Open `http://localhost:4200`. The dev server proxies `/api` to
`http://localhost:5099` via `frontend/proxy.conf.json`.

Production build:

```powershell
cd frontend
npm run build
```

## API surface

| Method | Route                     | Notes                              |
|--------|---------------------------|------------------------------------|
| POST   | `/api/auth/token`         | `{ account, pwd }` → JWT + user    |
| GET    | `/api/auth/me`            | Current user (Bearer token)        |
| CRUD   | `/api/users`              | List / get / create / update / delete |
| CRUD   | `/api/roles`              | Includes assigned devices          |
| CRUD   | `/api/devices`            | `?userAccount=` filters by role    |
| GET/POST | `/api/events`           | Latest event per device / upsert   |
| GET    | `/api/events/stream`      | Live SSE stream: `snapshot` on connect, `event` only when `POST /api/events` changes data, `ping` heartbeat |
| GET    | `/api/news`               | Live Bavaria traffic news (BR.de feed), 2-minute cache; `?force=true` bypasses |
| POST   | `/api/ai/summary`         | `{ stats }` → LLM fleet summary (deterministic fallback) |
| POST   | `/api/ai/search`          | `{ query }` → `{ search }` HTML answer via Tavily + LLM (BR.de feed for Bavaria traffic queries) |
| POST   | `/api/ai/data`, `/api/ai/data/deep` | Multipart `file` upload → `{ html }` report with ECharts chart + LLM narrative |
| POST   | `/api/ai/traffic/cars`    | `{ url, conf?, vehicle_classes? }` → YOLOv8 vehicle counts + annotated JPEG |
| GET    | `/api/logs/files`         | Dated log files under `logs/` (newest first) |
| GET    | `/api/logs/tail`          | `?file=current|YYYY-MM-DD.log&lines=200` → last N lines |
| GET    | `/api/logs/stream`        | Same parameters as `tail`; Server-Sent Events live tail |

All `/api/ai/*`, `/api/logs/*`, and `/api/events/*` routes require a Bearer token. `/api/news` is public.

The Angular frontend consumes `/api/events/stream` with `fetch` + `Authorization`
instead of polling `/api/events`; the backend pushes an `event` only when the event
data actually changes (an unchanged `POST` is not broadcast). The stream reconnects
automatically after a drop. On any `401` the auth interceptor clears the in-memory
`AuthService` state and redirects to `/login`, so an expired token cannot bounce
between `/login` and `/home` and flood the API.

The backend writes one dated file per day to `logs/<YYYY-MM-DD>.log` (git-ignored).
Each line is one of: API I/O (`<time> | METHOD path - status (ms) | reqCT=… | respCT=… | req=… | resp=…`),
backend logging (`<time> | LEVEL Category: message`) or console output. Long-lived
SSE streams (`/api/logs/stream`, `/api/events/stream`) are excluded from API I/O logging.
The Angular **Logs** page (`/logs`) streams the current file live over SSE, lets you
switch to older files, pause, filter, and expand API rows to inspect request/response bodies.

## AI features

### Search assistant (`POST /api/ai/search`)

Ported from the NestJS `ai-search.service.ts` pipeline:

1. **Query understanding** – the LLM rewrites the question into search keywords
   (skipped when no LLM is configured).
2. **Retrieval** – Bavaria traffic questions (Bayern + traffic keywords) use the
   live BR.de feed instead of the web; everything else uses Tavily
   (`search_depth=basic`, answer + top results).
3. **Answer synthesis** – the LLM returns HTML (headings, lists, links, code
   blocks), answering in the language of the question.
4. **Caching** – answers are cached for 5 minutes per query.
5. **Degradation** – if search or the LLM is unavailable, the endpoint falls
   back to answering from model knowledge or returns the raw results as
   pre-formatted HTML.

### Fleet summary (`POST /api/ai/summary`)

Accepts `{ "stats": { deviceCounts, activeCount, offlineCount, errorCount, recUpdDevices } }`
and asks the LLM for a concise plain-text summary. Without an LLM key (or if the
call fails) it returns a deterministic summary built from the same numbers.
A missing `stats` object returns HTTP 400.

### Data analysis (`POST /api/ai/data`, `/api/ai/data/deep`)

Multipart upload with the field name `file`; the response is
`{ "html": "<!doctype html>…" }` and is rendered by the frontend in an iframe.

- **Formats**: `.csv`, `.tsv`, `.xls`, `.xlsx`, `.json`, `.jsonl`, `.ndjson`,
  `.xml`, `.html`, `.htm` (max 50 MB; Kestrel is configured for 60 MB).
- **Parsing**: quoted CSV, Excel workbooks (first sheet), nested JSON (largest
  record array), XML element groups and HTML tables.
- **Analysis**: numeric/categorical statistics, time-column detection (month
  name/number, date, year, quarter, day), aggregation for charting, and IQR
  (Tukey fence) outlier detection with z-scores.
- **Output**: a self-contained HTML report with an ECharts line/bar chart
  (anomalies highlighted as a scatter series), a statistics table, an anomaly
  section and a narrative. Deep mode asks the LLM for a longer report
  (background, trends, comparisons, recommendations).
- **Fallback**: without an LLM key, or on timeout, the narrative is generated
  deterministically so the report is always returned.
- **Caching**: reports are cached in memory by file hash and mode.

### Traffic detection (`POST /api/ai/traffic/cars`)

`{ "url": "https://…/snapshot.jpg", "conf": 0.2, "vehicle_classes": ["car","truck"] }`

The service validates the URL, locates `ai/traffic_detect.py` and a YOLOv8
weights file, then runs Python (90-second timeout) and returns:

```json
{ "vehicles": 1, "by_class": { "bus": 1 }, "image_base64": "data:image/jpeg;base64,…" }
```

Only `http`/`https` URLs are accepted; missing URL or invalid scheme returns
HTTP 400, and missing Python/model/dependency returns HTTP 503 with a `detail`
message that names the missing piece.

## Notes

- EF maps `DateTime` to PostgreSQL `timestamp without time zone` to match the
  shared schema, using a value converter so `DateTime.UtcNow` values round-trip
  correctly (Npgsql otherwise rejects UTC `Kind` for that column type).
- Table/column names are mapped explicitly to the existing lowercase schema.
- The backend targets PostgreSQL exclusively via the Npgsql provider.
- `/api/news` proxies the public BR.de traffic feed
  (`br.de/verkehrskarte/verkehrsdaten/verkehrsmeldungen.json`), so the server
  needs outbound internet access. Responses are cached for two minutes; an
  upstream failure returns HTTP 502 with a `detail` message.
- LLM calls retry with exponential backoff on HTTP 429/500/502/503/504 and use
  per-request timeouts (60 s for summaries, 90 s for search/understanding,
  150 s for report narratives); `AiException` status codes are surfaced to the
  client as `{ "detail": "…" }`.
- AI reports and searches format numbers with the invariant culture, so output
  does not depend on the server locale.
