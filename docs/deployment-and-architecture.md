# Deployment & Architecture Guide

Team study reference for **dinospliceru** (Lab Assignment #3). Every team member should be able to explain how the app is structured, how it is hosted publicly, how changes deploy from `main`, how migrations and observability work, and what to check if the site goes down.

---

## 1. Elevator Pitch (Problem & Value Proposition)

- **Who it is for:** Everyday users, students, and gamers who need to quickly trim clips, shrink videos under upload caps (like Discord's 10 MB limit), convert formats, or split long recordings.
- **Problem solved:** Doing these tasks today means jumping between multiple ad-heavy websites, re-uploading large files at every step, or installing heavy desktop software.
- **Value proposition:** **dinospliceru** puts cutting, compressing, converting, and splicing into one fast browser workspace where any tool output can be chained straight into the next tool, with zero account creation (isolated 48-hour browser sessions).

---

## 2. Production Deployment Architecture

**Public URL:** `https://m0therbase.comet-artichoke.ts.net/`

```text
Internet User (HTTPS)
        │
        ▼
┌──────────────────────────────────────────────────────────┐
│  Tailscale Funnel (Public DNS + Automatic TLS / HTTPS)   │
│  https://m0therbase.comet-artichoke.ts.net               │
│                                                          │
│    /     ──────────► http://127.0.0.1:3002/              │
│    /api  ──────────► http://127.0.0.1:5000/api           │
│    (/health and /metrics are NOT routed publicly)        │
└──────────────┬───────────────────────────┬───────────────┘
               │                           │
               ▼                           ▼
┌────────────────────────────┐  ┌──────────────────────────────────┐
│ dinosplicer-frontend       │  │ dinosplicer-api                  │
│ systemd --user service     │  │ systemd --user service           │
│ serve -s dist -l 3002      │  │ dotnet DinoSplicer.Api.dll       │
│ (Node 24, static React     │  │ (.NET 10, ASPNETCORE_ENVIRONMENT │
│  build with                │  │  =Production, 0.0.0.0:5000)      │
│  VITE_API_BASE_URL="")     │  │                                  │
└────────────────────────────┘  │  ├── System FFmpeg / FFprobe     │
                                │  ├── Local disk: storage/        │
                                │  └── /health & /metrics (local)  │
                                └───────────────┬──────────────────┘
                                                │ localhost:5432
                                                ▼
                                ┌──────────────────────────────────┐
                                │ dinosplicer-postgres (Docker)    │
                                │ Image: postgres:18-alpine        │
                                │ Restart: unless-stopped          │
                                └──────────────────────────────────┘
```

### 2.1 Public Domain, Reverse Proxy & TLS (Tailscale Funnel)

- **What Tailscale Funnel does:** Exposes local ports on the Linux host to the public internet under a `*.ts.net` domain (`https://m0therbase.comet-artichoke.ts.net/`) with **automatic HTTPS certificates (Let's Encrypt)** managed by Tailscale, so no manual certbot renewal or router port-forwarding is required.
- **Path-based reverse proxying:**
  - `/` → `http://127.0.0.1:3002/` (frontend static server)
  - `/api` → `http://127.0.0.1:5000/api` (ASP.NET Core backend)
- **Why same-origin matters (no CORS in production):**
  - The frontend is built with `VITE_API_BASE_URL=` (empty string) in `frontend/.env`.
  - In `frontend/src/api/apiClient.ts`, an empty `VITE_API_BASE_URL` resolves requests to relative paths (`/api/...`) on the exact same origin (`https://m0therbase.comet-artichoke.ts.net`).
  - Because browser requests stay same-origin, **CORS is not needed in production** (in `src/DinoSplicer.Api/Program.cs`, the `DevCors` policy is only registered when `ASPNETCORE_ENVIRONMENT=Development`).
  - Same-origin HTTPS also ensures the `dino_session_id` cookie (`HttpOnly`, `SameSite=Lax`, `Secure=true` in non-Development) is sent reliably on every API request without cross-site cookie issues.
- **Why `/health` and `/metrics` are not routed through Funnel:**
  - Tailscale Funnel only forwards `/` and `/api`. Keeping `/metrics` off the public internet prevents leaking runtime/operational telemetry while keeping it reachable locally (or privately over Tailnet) for Prometheus scraping and health checks.

### 2.2 Host & Process Setup (`systemd --user` + Docker)

The app runs on a dedicated Linux server as a non-root user with **`Linger=yes`** enabled (`loginctl enable-linger <user>`). Lingering makes `systemd --user` services start automatically on server boot (`default.target`) even when nobody is logged in over SSH.

1. **Backend (`dinosplicer-api.service`):**
   - Runs the published Release binary: `dotnet <deploy-dir>/api/DinoSplicer.Api.dll` (.NET 10).
   - Working directory is separated from the git checkout so `git pull` / builds never interfere with the running binary or uploaded media in `<deploy-dir>/api/storage/`.
   - **Environment variables injected by systemd (not stored in the repo):**
     - `ASPNETCORE_ENVIRONMENT=Production`
     - `ASPNETCORE_URLS=http://0.0.0.0:5000/`
     - `ConnectionStrings__DefaultConnection=Host=localhost;Port=5432;Database=dinosplicer;Username=<user>;Password=<password>`
   - Uses the host's installed `ffmpeg` / `ffprobe` binaries on `PATH`.
   - Resilience: `Restart=always`, `RestartSec=5`.

2. **Frontend (`dinosplicer-frontend.service`):**
   - Runs `serve -s dist -l 3002` (Node 24) from the frontend directory.
   - The `-s` flag enables single-page application (SPA) fallback so unknown paths serve `index.html`.
   - Resilience: `Restart=always`, `RestartSec=5`.

3. **Database (`dinosplicer-postgres` Docker container):**
   - Runs `postgres:18-alpine` (matching the Testcontainers integration test image) listening on port `5432`.
   - Restart policy: `unless-stopped`, so Docker automatically restarts PostgreSQL after a crash or server reboot.

### 2.3 Automated Deployment Pipeline (CD via `systemd` Timer)

Changes merged to `main` are deployed automatically every 2 minutes:

- **`dinosplicer-autoupdate.timer`:** Fires 1 minute after boot and every **2 minutes** thereafter, triggering `dinosplicer-autoupdate.service`.
- **`deploy-dinosplicer.sh`** executes the following steps:
  1. Runs `git fetch origin main` in the repo directory.
  2. Compares `HEAD`, `origin/main`, and `<deploy-dir>/.deployed_commit` (also supports `--force`). If unchanged, exits immediately.
  3. Runs `git pull origin main`.
  4. Ensures the `dinosplicer-postgres` Docker container exists, is running, and accepts connections (`pg_isready`).
  5. Restores NuGet packages and runs `dotnet ef database update`.
  6. Publishes the backend in Release mode (`dotnet publish -c Release`) to `<deploy-dir>/api`.
  7. Ensures `frontend/.env` sets `VITE_API_BASE_URL=`, then runs `npm install` and `npm run build` to refresh `dist/`.
  8. Restarts `dinosplicer-api` and `dinosplicer-frontend` via `systemctl --user restart`.
  9. Records the deployed commit hash into `<deploy-dir>/.deployed_commit`.

---

## 3. Database & Automatic EF Core Migrations

### Schema & Naming
- `AppDbContext` (`src/DinoSplicer.Api/Data/AppDbContext.cs`) manages 5 entities: `Videos`, `SpliceJobs`, `SpliceOutputs`, `CutJobs`, and `CompressionJobs`.
- All tables, columns, constraints, and indexes use `snake_case` via `EFCore.NamingConventions` (`UseSnakeCaseNamingConvention()`).
- Cascading deletes remove child jobs and splice outputs when a source `Video` is deleted.

### What Happens When the App Starts
In `src/DinoSplicer.Api/Program.cs`:
1. If `Database:MigrateOnStartup` is `true` (default), the API opens a DI scope and calls `await dbContext.Database.MigrateAsync()`.
2. EF Core queries PostgreSQL's `__EFMigrationsHistory` table and applies **only** migrations that have not been applied yet. Starting against a completely empty database automatically creates the full schema.
3. Next, if `Database:RecoverInterruptedJobsOnStartup` is `true` (default), `StartupJobRecoveryService` marks any `Video`, `CutJob`, `CompressionJob`, or `SpliceJob` left in `Uploaded`, `Pending`, or `Processing` (e.g., due to a crash or deploy restart) as `Failed` and deletes partial output directories.

### Why Both Startup `MigrateAsync()` and `dotnet ef database update` Work Safely
- EF Core migrations are **idempotent** because applied migration IDs are tracked in `__EFMigrationsHistory`.
- In local dev and fresh clones, `MigrateAsync()` on startup means developers just start PostgreSQL and run `dotnet run` with zero manual DB steps.
- In production, `deploy-dinosplicer.sh` runs `dotnet ef database update` before restarting the API; when the API starts, `MigrateAsync()` sees zero pending migrations and becomes a fast no-op.
- **Trade-off to know for Q&A:** Startup `MigrateAsync()` is ideal for a single-instance app, whereas multi-replica cloud deployments usually disable `Database:MigrateOnStartup=false` and run migrations as a separate pre-deploy job to avoid concurrent DDL races.

### How Any Team Member Adds a Migration
1. Update the entity model and/or `AppDbContext.OnModelCreating`.
2. Generate a descriptively named migration from the repo root:
   ```bash
   dotnet ef migrations add <DescriptiveMigrationName> \
     --project src/DinoSplicer.Api --startup-project src/DinoSplicer.Api
   ```
3. Commit the generated files under `src/DinoSplicer.Api/Migrations/` (and add/update schema tests). The migration will apply automatically on next startup.

---

## 4. Application Architecture & Concurrency

### End-to-End Async Job Flow
Video processing with FFmpeg is CPU/IO heavy and can take seconds to minutes, so controllers **never** run FFmpeg inside an HTTP request:
1. Client sends a request (e.g., `POST /api/videos/{id}/compress`, `/cut`, `/splice`, or `POST /api/videos` upload).
2. Controller validates inputs via dedicated validators (`ICutRequestValidator`, `ICompressionRequestValidator`, `ISpliceRequestValidator`), saves a job row with status `Pending` (or `Uploaded`), and pushes the `Guid` into an in-memory `IBackgroundJobQueue<T>` backed by `System.Threading.Channels.Channel<Guid>`.
3. Controller immediately returns `201 Created` / `202 Accepted`.
4. A dedicated `BackgroundService` worker (`VideoProcessingWorker`, `CutProcessingWorker`, `CompressionProcessingWorker`, `SpliceProcessingWorker`) reads the ID, acquires a per-video processing lease from `VideoAccessCoordinator`, runs FFmpeg/FFprobe asynchronously, updates live progress in `JobProgressTracker`, and saves the final `Ready` (or `Failed`) status.
5. Frontend polls job status until `Ready`, then enables download or **Use in Workspace** (`POST /api/videos/from-job`), which copies the output into `Videos` as a first-class workspace item for chaining.

### Key Concurrency & Lifecycle Mechanisms
- **Per-video read/delete locking (`VideoAccessCoordinator`):** Multiple jobs (e.g., cut + compress) can read the same source video concurrently via processing leases (`TryAcquireProcessingLease`), while deletion (`TryAcquireDelete`) is mutually exclusive with active readers, preventing FFmpeg from crashing on a deleted file.
- **Anonymous sessions (`SessionCookieMiddleware`):** Issues a `Guid` cookie (`dino_session_id`, `HttpOnly`, `SameSite=Lax`, `Secure` outside Development) with a sliding 48-hour window (`VideoRetention:RetentionHours`). Every query filters by `SessionId` and `ExpiresAt > now`.
- **Expired video cleanup (`VideoCleanupWorker`):** Runs on a `PeriodicTimer` (default every 30 minutes) and deletes expired videos and disk outputs only when no active jobs reference them.
- **Centralized error handling (`DomainExceptionHandler`):** Maps custom `DinoSplicerException` subclasses (`DomainValidationException` → `400`, `ResourceNotFoundException` → `404`, `ResourceConflictException` → `409`, `MediaProcessingException` → `500`) into consistent JSON `ApiError` responses with machine-readable error codes instead of raw stack traces.

---

## 5. Observability (OpenTelemetry, Prometheus & Grafana)

### 5.1 Health Checks: Liveness vs. Readiness
- **Liveness** answers: *"Is the process alive and not deadlocked?"* (typically checks no external dependencies; if liveness fails, restart the process).
- **Readiness** answers: *"Can this instance serve real traffic right now?"* (checks critical dependencies like PostgreSQL; if readiness fails, stop routing traffic until dependencies recover).
- **Our implementation:** `GET /health` (`src/DinoSplicer.Api/Program.cs` + `DatabaseHealthCheck.cs`) runs `dbContext.Database.CanConnectAsync()` and returns `200 Healthy` when PostgreSQL is reachable or `503 Unhealthy` when it is down, acting as a **readiness** check.

### 5.2 Metric Types (Counter vs. Gauge vs. Histogram)
- **Counter:** Monotonically increasing total (only goes up, resets to 0 on restart). Used with `rate()` or `increase()` in PromQL.
  - *Our examples (`src/DinoSplicer.Api/Observability/DinoSplicerMetrics.cs`):*
    - `dinosplicer_jobs_started_total` (tagged by `job_type`: `metadata`, `cut`, `compression`, `splice`)
    - `dinosplicer_jobs_completed_total` (tagged by `job_type`)
    - `dinosplicer_jobs_failed_total` (tagged by `job_type`)
    - `dinosplicer_cleanup_deletions_total` (tagged by `reason`: `user_delete`, `failed_job_cleanup`, `expired`)
- **Gauge:** Point-in-time value that can go up and down (e.g., current memory or active threads).
  - *Our examples (`System.Runtime` meter registered in `Program.cs`):* `.NET GC Heap Size by Generation`, `.NET Thread Pool` thread/queue counts.
- **Histogram:** Records distributions of measurements into predefined buckets so Prometheus can compute percentiles (`p50`, `p95`) with `histogram_quantile()`.
  - *Our examples (`DinoSplicerMetrics.cs` + explicit bucket views in `Program.cs`):*
    - `dinosplicer_jobs_duration_seconds` (buckets `0.1s`–`600s`, tagged by `job_type` & `outcome`)
    - `dinosplicer_upload_size_bytes` (buckets `64 KB`–`500 MB`)
    - Standard ASP.NET Core `http_server_request_duration_seconds`

### 5.3 Distributed Tracing & Correlated Logging
- Workers emit OpenTelemetry `Activity` spans via `DinoSplicerTelemetry.WorkersActivitySource` (`DinoSplicer.Workers`), tagging each span with `job.type`, `video.id`, and `job.id`.
- `DinoSplicerTelemetry.BeginWorkerLogScope(...)` attaches `JobId`, `VideoId`, `TraceId`, and `SpanId` to `ILogger` scopes (`Logging:Console:IncludeScopes=true`), so every log line can be correlated directly to a job and trace.

### 5.4 Grafana Dashboard & Alert Rules
Starting `docker compose -f observability/docker-compose.yml up -d` starts Prometheus (`:9090`) scraping `/metrics` every 15s and Grafana (`:3000`) with auto-provisioned assets from `observability/`:

- **Dashboard (`DinoSplicer Observability`):**
  - *Service & HTTP Overview:* **API Status** (`up`), **HTTP Request Rate (5m)**, **HTTP Request Duration (p50 / p95)**, **HTTP Requests by Status Code**.
  - *FFmpeg Background Jobs:* **FFmpeg Job Failure Rate (5m)**, **FFmpeg Jobs (5m window)** (started/completed/failed), **FFmpeg Job Duration p95 by Type**.
  - *Uploads, Cleanup & .NET Runtime:* **Video Upload Size Distribution**, **Total Cleanup Deletions**, **Cleanup Deletions by Reason (15m)**, **.NET GC Heap Size by Generation**, **.NET Thread Pool**.
- **Provisioned Alert Rules (`observability/grafana/provisioning/alerting/alerts.yml`):**
  1. **`DinoSplicer API Down`** *(critical, `for: 1m`)*: fires when `up{job="dinosplicer-api"} < 1` (or no data) for 1 minute.
  2. **`High FFmpeg Job Failure Rate`** *(warning, `for: 2m`)*: fires when > 25% of background FFmpeg jobs fail over a 5-minute window (with at least 3 jobs started).
  3. **`Slow FFmpeg Processing (p95 > 60s)`** *(warning, `for: 5m`)*: fires when p95 FFmpeg job duration exceeds 60 seconds for 5 minutes.
- **How to demo live during presentation:**
  - *Metrics moving:* Upload a video and run a Cut/Compress job, then refresh `GET /metrics` or the Grafana dashboard to show `dinosplicer_upload_size_bytes`, `dinosplicer_jobs_started_total`, `dinosplicer_jobs_completed_total`, and HTTP counters incrementing live.
  - *Alert firing:* Stop the local API process for ~1 minute while Prometheus/Grafana are running and watch **`DinoSplicer API Down`** transition `Normal` → `Pending` → `Firing` in Grafana Alerting.

---

## 6. Incident Runbook: What to Check If the Site Goes Down

If `https://m0therbase.comet-artichoke.ts.net/` is unreachable or returning `502`/`503`:

1. **Check Tailscale Funnel (public ingress & TLS):**
   - `tailscale funnel status`: confirm `/` → `127.0.0.1:3002` and `/api` → `127.0.0.1:5000/api` are active.
2. **Check `systemd --user` services:**
   - `systemctl --user status dinosplicer-api dinosplicer-frontend`
   - `journalctl --user -u dinosplicer-api -n 50 --no-pager` (look for startup exceptions, DB connection errors, or FFmpeg failures).
3. **Check backend health directly on localhost:**
   - `curl -i http://127.0.0.1:5000/health`: `200 Healthy` means API + PostgreSQL are up; `503 Unhealthy` points straight to PostgreSQL.
4. **Check PostgreSQL Docker container:**
   - `docker ps -a --filter name=dinosplicer-postgres`
   - `docker exec dinosplicer-postgres pg_isready -U postgres`
   - `docker logs --tail 50 dinosplicer-postgres`
5. **Check disk space (video storage):**
   - `df -h`: check whether `<deploy-dir>/api/storage/` filled the disk.
6. **Check recent auto-deploy runs:**
   - `systemctl --user status dinosplicer-autoupdate.timer dinosplicer-autoupdate.service`
   - `journalctl --user -u dinosplicer-autoupdate.service -n 50 --no-pager` (see if a bad build/migration broke the latest deploy).

---

## 7. Quick Architecture & SOLID Talking Points

- **Dependency Inversion & DI:** Core services are registered through interfaces (`IVideoSplicer`, `IVideoCutter`, `IVideoCompressor`, `IVideoMetadataExtractor`, `IFileSystem`, `IBackgroundJobQueue<T>`, `IVideoAccessCoordinator`, `IVideoDeletionService`, `IStartupJobRecoveryService`, `ISessionContext`), making unit tests fast and isolated.
- **Open/Closed & Generics:** `IBackgroundJobQueue<T>` / `BackgroundJobQueue<T>` is an open-generic singleton that automatically provides an independent `Channel<Guid>` per job entity type (`Video`, `SpliceJob`, `CutJob`, `CompressionJob`) without duplicating queue code.
- **Custom Exception Hierarchy:** `DinoSplicerException` subclasses let domain logic throw semantic exceptions translated centrally by `DomainExceptionHandler` into `ApiError` JSON.
- **Known trade-offs to be honest about if asked:**
  - `VideoController` and `FFMpegVideoCompressor` have grown large as features accumulated and are prime candidates for splitting (e.g., extracting video promotion/query logic into a service and separating FFmpeg argument building from process execution).
  - Several controllers still query `AppDbContext` directly for simple reads/ownership checks; introducing a query/repository service layer behind interfaces would tighten Dependency Inversion further.
