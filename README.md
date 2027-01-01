# aspnet-postgres-ai — Agent Control System

`aspnet-postgres-ai` is an ASP.NET Core (net10.0) Web API backed by **PostgreSQL**,
with an Angular 21 single-page frontend. It is a functional port of the
Python and NestJS reference apps and shares the same `dzservice` database
schema, so all backends can run against the same data. Authentication/password
formats, CRUD validation, event persistence/SSE/WebSocket/gRPC, Prometheus
metrics, AI summary fallbacks, traffic validation, news parsing and data
analysis file formats are behavior-compatible with the companion Python
backend.

The backend is defined by `aspnet-postgres-ai.csproj` (opened through
`aspnet-postgres-ai.slnx`); sample API requests live in
`aspnet-postgres-ai.http`.

## Stack

| Part     | Technology                                             |
|----------|--------------------------------------------------------|
| Backend  | ASP.NET Core 10, EF Core 10, Npgsql provider, JWT, gRPC (`Grpc.AspNetCore`) |
| Database | PostgreSQL (existing schema: users, devices, roles, roledevices, events) |
| AI       | OpenAI-compatible LLM (NVIDIA NIM / OpenRouter), Tavily web search, YOLOv8 traffic detection |
| Parsing  | CsvHelper-style manual CSV/TSV reader, ExcelDataReader (xls/xlsx), Parquet.Net (parquet), Apache.Arrow (feather), System.Text.Json, AngleSharp (HTML), XML, PBIX bridge (`pbixray`) |
| Frontend | Angular 21 (standalone components, signals), Bootstrap 5, Chart.js, echarts, Leaflet |

## Project layout

```
ai/traffic_detect.py     YOLOv8 bridge invoked by /api/ai/traffic/cars
ai/pbix_extract.py       PBIX bridge invoked by /api/ai/data (pbixray)
Controllers/             Auth, Users, Roles, Devices, Events, News, Ai, Logs
Services/                LlmService, AiSearchService, AiSummaryService,
                         DataAnalysisService, TrafficService, NewsService,
                         EventsBroadcaster, EventsService, MetricsService,
                         LogFileStore, DailyFileLoggerProvider
Middleware/              ApiIoLoggingMiddleware (one API I/O log line per request),
                         MetricsMiddleware (Prometheus counters/histograms)
Grpc/                    Auth/Device/Event gRPC services, JWT interceptor and
                         the separate h2c Kestrel host on port 50051
Protos/                  aspnet_postgres/v1/*.proto (gRPC contract)
Models/                  EF entities, DbContext, DTOs
Helpers/                 Password hashing, seeding, JWT creation/validation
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
- *Optional, for `.pbix` analysis:* Python 3.10+ with `pbixray` and `pandas`
  (found via `PYTHON_PATH`, default `python`); the bridge is `ai/pbix_extract.py`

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
| `PYTHON_PATH`        | Python executable for YOLO detection and PBIX extraction (default `python`) |
| `YOLO_MODEL_PATH`    | Path to `yolov8n.pt` (falls back to the repo root, `ai/`, then the current directory) |
| `GRPC_HOST`          | gRPC bind address (default `0.0.0.0`)                         |
| `GRPC_PORT`          | Plaintext HTTP/2 gRPC port (default `50051`)                   |

Every value can be overridden with environment variables (double underscores for
nested keys), e.g.:

```powershell
$env:ConnectionStrings__DefaultConnection = "Host=localhost;Port=5432;Database=dzservice;Username=postgres;Password=123456"
$env:LLM_API_KEY = "nvapi-..."
$env:TAVILY_API_KEY = "tvly-..."
```

Passwords are stored with **bcrypt** (12 rounds), matching the Python reference
app, and login also accepts the older `PBKDF2-SHA256 salt:hash` (100,000
iterations) and plaintext values so both backends can share the `users` table.
JWT tokens expire after 8 hours. Login accepts `{ account, password }`; invalid
credentials return `401` and inactive accounts return `400`.
`POST /api/auth/hashPwd` accepts `{ password }` and returns the bcrypt hash string.

## Run the backend

```powershell
dotnet run --project aspnet-postgres-ai.csproj
```

The development profile listens on `http://localhost:5099` (Swagger at
`/swagger`), and a second plaintext HTTP/2 Kestrel host serves gRPC on
`0.0.0.0:50051` (`GRPC_HOST`/`GRPC_PORT`). On first start the API:

1. Calls `EnsureCreated` (no-op when tables already exist).
2. Creates the `events` table if missing.
3. Seeds roles and sample cameras when those tables are empty, and creates the
   `admin` user whenever that account is missing (existing data is preserved).
4. Pre-warms the BR.de traffic cache in the background (startup is not blocked
   if the feed is slow or unreachable; the first request fetches live).
5. Starts the gRPC server and stops it gracefully when the API shuts down.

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
| POST   | `/api/auth/token`         | `{ account, password }` → JWT + user (`401` invalid credentials, `400` inactive) |
| GET    | `/api/auth/me`            | Current user (Bearer token)        |
| POST   | `/api/auth/hashPwd`       | `{ password }` → bcrypt hash string (public) |
| CRUD   | `/api/users`              | List / get / create / update / delete |
| CRUD   | `/api/roles`              | Includes assigned devices          |
| CRUD   | `/api/devices`            | `?userAccount=` filters by role    |
| GET/POST | `/api/events`           | Latest event per device / upsert   |
| GET    | `/api/events/stream`      | Live SSE stream: `snapshot` on connect, `event` only when `POST /api/events` changes data, `ping` heartbeat; auth via Bearer header or `?token=` |
| GET    | `/api/events/ws` (alias `/events/ws`) | WebSocket events: `{"kind":"snapshot","payload":[...]}` on connect, live `{"kind":"event","payload":{...}}`, `ping` → `{"kind":"pong","time":"..."}`; `?token=<jwt>`; invalid/missing token closes with code `4401` |
| GET    | `/metrics`                | Prometheus text metrics (`aspnet_http_requests_total`, `aspnet_http_request_duration_seconds`, `aspnet_http_requests_in_progress`); scrapes of `/metrics` are excluded |
| gRPC   | `:50051` plaintext h2c    | `aspnet_postgres.v1.AuthService`, `DeviceService`, `EventService` (shared JWT + event state with REST/WebSocket) |
| GET    | `/api/news`               | Live Bavaria traffic news (BR.de feed), 2-minute cache; `?force=true` bypasses |
| POST   | `/api/ai/summary`         | `{ stats }` → LLM fleet summary (deterministic fallback) |
| POST   | `/api/ai/search`          | `{ query }` → `{ search }` HTML answer via Tavily + LLM (BR.de feed for Bavaria traffic queries) |
| POST   | `/api/ai/data`, `/api/ai/data/deep` | Multipart `file` upload → `{ html }` report with ECharts chart + LLM narrative |
| POST   | `/api/ai/traffic/cars`    | `{ url, conf?, vehicle_classes? }` → YOLOv8 vehicle counts + annotated JPEG |
| GET    | `/api/logs/files`         | Dated log files under `logs/` (newest first) |
| GET    | `/api/logs/tail`          | `?file=current|YYYY-MM-DD.log&lines=200` → last N lines |
| GET    | `/api/logs/stream`        | Same parameters as `tail`; Server-Sent Events live tail |

All `/api/ai/*`, `/api/logs/*`, and `/api/events/*` routes require a Bearer token
(except `/api/events/stream`, which also accepts `?token=<jwt>` for browser
`EventSource` clients, and `/api/events/ws`, which takes `?token=<jwt>`).
`/api/auth/token`, `/api/auth/hashPwd`, `/api/news`, `/metrics`, `/swagger` and
`/openapi` are public.

The WebSocket endpoint uses the same JWT contract as the REST API (tokens from
either the ASP.NET or Python login endpoint are accepted), subscribes before
reading its snapshot so no event is missed, and keeps the change-only broadcast
semantics. `/api/events/ws` is also reachable at `/events/ws`.

### gRPC API (`:50051`)

The gRPC server speaks plaintext HTTP/2 (h2c) and uses the contract in
`Protos/aspnet_postgres/v1/*.proto` (`package aspnet_postgres.v1;`), generated
into the `AspnetPostgres.V1` namespace:

- `AuthService.Login` (public) — returns `{ accessToken, tokenType: "bearer" }`;
  invalid credentials return `UNAUTHENTICATED`, inactive accounts
  `PERMISSION_DENIED`.
- `DeviceService` — `ListDevices` (optional `user_account` role filter),
  `GetDevice`, `CreateDevice`, `UpdateDevice`, `DeleteDevice`. Missing devices
  return `NOT_FOUND`; duplicate codes return `ALREADY_EXISTS` with
  `Device with code "<code>" already exists`.
- `EventService` — `PublishEvent` (trims fields and normalizes `event_time`) and
  `WatchEvents` (server stream: an `EventSnapshot` on connect, then live
  `Event` messages).

All methods except `AuthService.Login` require
`authorization: Bearer <jwt>` metadata and accept tokens from either the ASP.NET
or Python login endpoint. Event publishes over REST, WebSocket, or gRPC update
the same database state and fan out to SSE, WebSocket and gRPC `WatchEvents`
subscribers (unchanged publishes still are not broadcast). The gRPC host is
started and stopped with the main API and can be configured with `GRPC_HOST` and
`GRPC_PORT`.

### Prometheus metrics (`GET /metrics`)

`/metrics` is public and returns the Prometheus text exposition format
(`text/plain; version=0.0.4; charset=utf-8`):

- `aspnet_http_requests_total{method,route,status}` counter
- `aspnet_http_request_duration_seconds{method,route}` histogram with buckets
  `0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1, 2.5, 5, 10, 30, 60`
- `aspnet_http_requests_in_progress` gauge

Labels use lowercased route templates (e.g. `/api/devices/{id:int}`), with unmatched
paths grouped under `other` (or `static` for `/static/...`). Scrapes of
`/metrics` itself are excluded from the counters.

Users and devices return `201` on creation; duplicate accounts/device codes return
`409` (accounts/codes are trimmed before the duplicate check and database conflicts
are translated to `409`). Updates are partial for users; role names/device codes are
trimmed, unknown role device IDs are ignored, and missing roles/devices/users return
`404`.

The Angular frontend consumes `/api/events/stream` with `fetch` + `Authorization`
instead of polling `/api/events`; the backend pushes an `event` only when the event
data actually changes (an unchanged `POST` is not broadcast). Event timestamps are
normalized to `YYYY-MM-DD HH:MM:SS` (UTC+2 for timestamps with an explicit offset;
naive timestamps keep their wall-clock value). The stream reconnects automatically
after a drop. On any `401` the auth interceptor clears the in-memory `AuthService`
state and redirects to `/login`, so an expired token cannot bounce between `/login`
and `/home` and flood the API.

The backend writes one dated file per day to `logs/<YYYY-MM-DD>.log` (git-ignored).
Each line is one of: API I/O (`<time> | METHOD path - status (ms) | reqCT=… | respCT=… | req=… | resp=…`),
backend logging (`<time> | LEVEL Category: message`) or console output. Long-lived
SSE/WebSocket streams (`/api/logs/stream`, `/api/events/stream`, `/api/events/ws`)
and `/metrics` are excluded from API I/O logging.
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

Accepts `{ "stats": { deviceCount/deviceCounts, activeCount, offlineCount, errorCount, recUpdDevices } }`
and asks the LLM for a concise plain-text summary. Keys are matched
case-insensitively and numeric strings (or JSON numbers) are accepted. Without an
LLM key (or if the call fails, returns no content, or the response is malformed) it
returns HTTP 200 with a deterministic summary built from the same numbers — or
`No devices are registered yet. Add devices to see a summary of their state.` when
the total is zero. A missing/non-object `stats` payload returns HTTP 400.

### Data analysis (`POST /api/ai/data`, `/api/ai/data/deep`)

Multipart upload with the field name `file`; the response is
`{ "html": "<!doctype html>…" }` and is rendered by the frontend in an iframe.

- **Formats**: `.csv`, `.tsv`, `.xls`, `.xlsx`, `.json`, `.jsonl`, `.ndjson`,
  `.parquet`, `.feather`, `.xml`, `.html`, `.htm`, `.pbix` (max 50 MB; Kestrel
  is configured for 60 MB). `.sql` uploads are rejected over HTTP with `400`;
  `.sql` files can only be run from the console. Unsupported extensions return
  `400` with the Python-compatible supported-format list.
- **Parsing**: quoted CSV, Excel workbooks (first sheet), nested JSON (largest
  record array), Parquet and Feather/Arrow tables, PBIX largest data table
  (via `ai/pbix_extract.py` + `pbixray`, skipping generated date tables), XML
  element groups and HTML tables.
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

Only `http`/`https` URLs are accepted: a missing `url` returns HTTP 400
(`Missing 'url' in request body.`), an invalid URL/scheme returns HTTP 400
(`The provided url is not a valid HTTP URL.`), and fetch/model/dependency failures
return HTTP 503 with a `detail` message starting with `Traffic detection failed:`
and a setup hint naming `PYTHON_PATH` and `YOLO_MODEL_PATH`. The YOLO weights are
resolved from `YOLO_MODEL_PATH`, then the repo root, `ai/`, and the current
directory.

## Notes

- EF maps `DateTime` to PostgreSQL `timestamp without time zone` to match the
  shared schema, using a value converter so `DateTime.UtcNow` values round-trip
  correctly (Npgsql otherwise rejects UTC `Kind` for that column type).
- Table/column names are mapped explicitly to the existing lowercase schema.
- The backend targets PostgreSQL exclusively via the Npgsql provider.
- `/api/news` proxies the public BR.de traffic feed
  (`br.de/verkehrskarte/verkehrsdaten/verkehrsmeldungen.json`), so the server
  needs outbound internet access. Responses are cached for two minutes and parsed
  defensively (string or array `absatz`, string/numeric coordinates and string
  booleans are tolerated); any upstream fetch or parsing failure returns HTTP 502
  with `detail` `Failed to fetch traffic data: ...`.
- LLM calls retry with exponential backoff on HTTP 429/500/502/503/504 and use
  per-request timeouts (60 s for summaries, 90 s for search/understanding,
  150 s for report narratives); `AiException` status codes are surfaced to the
  client as `{ "detail": "…" }`.
- AI reports and searches format numbers with the invariant culture, so output
  does not depend on the server locale.
