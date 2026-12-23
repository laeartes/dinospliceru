# dinospliceru

**Live App:** [https://m0therbase.duckdns.org/](https://m0therbase.duckdns.org/)

**Demo Video:** [https://youtu.be/DUWtHss-_Mo](https://youtu.be/DUWtHss-_Mo)

"dinospliceru" is a video editing tool that combines cutting, compression, format conversion, and splicing into one workspace for a more efficient workflow. Rather than switching between several separate tools online and re-uploading large files at every step, users can rely on "dinospliceru" as a single application that chains tools together with no account required.

## "Tiesiog UAB" Team Members

- **Mykolas** ★ [@laeartes](https://github.com/laeartes)

- **Dinas** [@DinasZaranka](https://github.com/DinasZaranka)

- **Žygimantas** [@raubatronas](https://github.com/raubatronas)

- **Airidas** [@AiridasM](https://github.com/AiridasM)

- ~~**Emilijus** [@Emilijus-Trinkunas](https://github.com/emilijus-trinkunas)~~


## Project

### Functionality

- Uploading selected videos (`.mp4`, `.mov`, `.mkv`, `.webm`, `.avi`, up to 500 MB)

- Splicing videos by length or size

- Cutting videos with in-browser preview

- Compressing videos by target file size or custom parameters (resolution, CRF, codec, speed, audio bitrate)

- Exporting and converting videos in a chosen file format (`.mp4`, `.webm`, `.mov`, `.mkv`, `.avi`)

- Chaining tool outputs straight back into the workspace without re-uploading

- Saving uploaded and edited videos privately in your browser session for 48 hours (no account required)

- Video queueing with live progress

### Versions

**ALPHA**

- Video uploading

- Video splicing

- Ability to download finished product

---

**BETA**

- Video cutting

- Video compression

- Custom parameters (resolution, CRF, etc.)

---

**FINAL**

- Standalone format conversion tab (`.mp4`, `.webm`, `.mov`, `.mkv`, `.avi`)

- Unified tool chaining across Cut, Compress, Convert, and Splice

- In-browser video streaming preview for saved videos

- Anonymous browser sessions with 48-hour retention and automatic cleanup

- Automatic database migrations and crash recovery on startup

- Observability stack (health check, OpenTelemetry metrics, Prometheus, Grafana)

- Public HTTPS deployment and CI pipeline with >= 80% test coverage

### Technology Stack

**Frontend**
- **Core:** React + TypeScript (via Vite)
- **Styling:** Tailwind CSS

**Backend**
- **Runtime & Framework:** .NET 10 / ASP.NET Core Web API (C# 14)
- **Media Processing:** FFmpeg / `FFMpegCore` wrapper
- **Database:** PostgreSQL
- **Observability:** OpenTelemetry, Prometheus, Grafana

## Live Deployment

Publicly hosted at [https://m0therbase.duckdns.org/](https://m0therbase.duckdns.org/).

See [docs/deployment-and-architecture.md](docs/deployment-and-architecture.md) for the deployment setup and architecture guide.


## Prerequisites

### Frontend

- **Node.js 24.x (LTS)** — [Download](https://nodejs.org/)

### Backend

- **.NET 10 SDK & ASP.NET Core Runtime** — [Download](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)
- **Docker** — required for PostgreSQL (`postgres:18-alpine`), integration tests, and the optional observability stack
- **FFmpeg** — must be installed and available on `PATH`

  | OS      | Installation |
  |---------|--------------|
  | Linux   | `sudo apt install ffmpeg` (Debian/Ubuntu), `sudo pacman -S ffmpeg` (Arch) |
  | macOS   | `brew install ffmpeg` |
  | Windows | `winget install ffmpeg` or download from [ffmpeg.org](https://ffmpeg.org/download.html) and add to `PATH` |

  Verify after install: `ffmpeg -version`

## Environment Variables

### Backend (`src/DinoSplicer.Api`)

| Variable | Default | Description |
|----------|---------|-------------|
| `ASPNETCORE_ENVIRONMENT` | `Development` (local) | Runtime environment (`Development` or `Production`). |
| `ASPNETCORE_URLS` | `http://localhost:5175` | URL(s) the API listens on. |
| `ConnectionStrings__DefaultConnection` | Local dev Postgres (`appsettings.Development.json`) | PostgreSQL connection string (required in production). |
| `Database__MigrateOnStartup` | `true` | Apply pending EF Core migrations automatically on startup. |
| `Database__RecoverInterruptedJobsOnStartup` | `true` | Mark jobs interrupted by a restart as failed on startup. |
| `FFMPEG_BINARY_PATH` | *(unset — uses `PATH`)* | Custom directory containing `ffmpeg` and `ffprobe`. |
| `FFMPEG_TEMP_PATH` | System temp directory | Temporary folder used during FFmpeg processing. |
| `VideoUpload__StoragePath` | `storage` | Directory for uploaded videos and generated outputs. |
| `VideoUpload__MaxFileSizeBytes` | `524288000` (500 MB) | Maximum upload file size in bytes. |
| `VideoUpload__MetadataTimeoutSeconds` | `30` | Timeout in seconds for video metadata extraction. |
| `VideoRetention__RetentionHours` | `48` | Hours uploaded and saved videos are kept before expiration. |
| `VideoRetention__CleanupIntervalMinutes` | `30` | Interval in minutes between expired-video cleanup runs. |

### Frontend (`frontend`)

| Variable | Default | Description |
|----------|---------|-------------|
| `VITE_API_BASE_URL` | `http://localhost:5175` | API base URL baked into the frontend build. Set to empty (`VITE_API_BASE_URL=`) when serving `/` and `/api` from the same domain. |

## Running the Program

### Frontend

Runs on `http://localhost:5173` by default and connects to the backend at `http://localhost:5175`. Set `VITE_API_BASE_URL` in `frontend/.env.local` to change this.

```bash
# Navigate to the frontend directory
cd frontend

# Install dependencies
npm install

# Run dev server (http://localhost:5173)
npm run dev

# Build for production
npm run build

# Run tests (watch mode)
npm test

# Run tests once (non-watch mode, useful for CI)
npm run test:run

# Run tests with code coverage (Linux, macOS, Windows)
npm run test:coverage

# Lint check
npm run lint
```

### Backend

Runs on `http://localhost:5175` (HTTP) and `https://localhost:7059` (HTTPS). In `Development` mode, CORS is configured to allow requests from `http://localhost:5173`.

```bash
# Run these commands from the repository root

# Build all projects
dotnet build

# Run API server (http://localhost:5175)
dotnet run --project src/DinoSplicer.Api

# Run tests
dotnet test

# Run tests with code coverage excluding EF Migrations (Linux, macOS, Windows)
dotnet test --collect:"XPlat Code Coverage" --settings coverlet.runsettings

# Format check
dotnet format --verify-no-changes
```
### Database (PostgreSQL)

```bash
# Run these commands from the repository root

# Start a local PostgreSQL instance (first time, or after removing the container)
docker run --name dinosplicer-postgres -e POSTGRES_PASSWORD=postgres -e POSTGRES_DB=dinosplicer -p 5432:5432 -d postgres:18-alpine

# Restart an existing stopped container
docker start dinosplicer-postgres

# Install the EF Core CLI tool if not already installed (only needed when creating new migrations)
dotnet tool install --global dotnet-ef

# Add a new migration after changing an entity or DbContext
dotnet ef migrations add <MigrationName> --project src/DinoSplicer.Api --startup-project src/DinoSplicer.Api
```

**Note:** Pending EF Core migrations are applied automatically on API startup (`Database:MigrateOnStartup=true`), so no manual `dotnet ef database update` step is needed. All contributors should use `postgres:18-alpine` for local development to match what the integration tests use.

### Observability (Prometheus & Grafana)

The backend exposes:
- `GET http://localhost:5175/health` — API + PostgreSQL connectivity health check (`200 Healthy` / `503 Unhealthy`)
- `GET http://localhost:5175/metrics` — OpenTelemetry HTTP, `.NET` runtime, and custom `DinoSplicer.Metrics` Prometheus metrics

```bash
# Linux: let the Prometheus container reach the API
dotnet run --project src/DinoSplicer.Api --urls http://0.0.0.0:5175

# Start Prometheus (http://localhost:9090) and Grafana (http://localhost:3000, admin/admin)
docker compose -f observability/docker-compose.yml up -d

# Stop the observability stack
docker compose -f observability/docker-compose.yml down
```

Grafana automatically provisions the Prometheus datasource, the **DinoSplicer Observability** dashboard, and alert rules from `observability/`.
