# dinospliceru

"dinospliceru" is a video editing tool that combines a variety of features into one for a more efficient workflow. Rather than switching between several separate tools online, users can rely on "dinospliceru" as a single application that keeps their workflow smooth and efficient.

## "Tiesiog UAB" Team Members

- **Mykolas** ★ [@laeartes](https://github.com/laeartes)

- **Dinas** [@DinasZaranka](https://github.com/DinasZaranka)

- **Žygimantas** [@raubatronas](https://github.com/raubatronas)

- **Airidas** [@AiridasM](https://github.com/AiridasM)

- **Emilijus** [@Emilijus-Trinkunas](https://github.com/emilijus-trinkunas)


## Project

### Functionality

- Uploading selected videos

- Splicing videos by length or size

- Cutting videos

- Exporting videos in a chosen file format

- Setting custom parameters

- Preset saving within an account

- Video queueing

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

- Stay Tuned Kings.

### Technology Stack

**Frontend**
- **Core:** React + TypeScript (via Vite)
- **Styling:** Tailwind CSS

**Backend**
- **Runtime & Framework:** .NET 10 / ASP.NET Core Web API (C# 14)
- **Media Processing:** FFmpeg / `FFMpegCore` wrapper
- **Database:** PostgreSQL


## Prerequisites

### Frontend

- **Node.js 24.x (LTS)** — [Download](https://nodejs.org/)

### Backend

- **.NET 10 SDK & ASP.NET Core Runtime** — [Download](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)
- **FFmpeg** — must be installed and available on `PATH`

  | OS      | Installation |
  |---------|--------------|
  | Linux   | `sudo apt install ffmpeg` (Debian/Ubuntu), `sudo pacman -S ffmpeg` (Arch) |
  | macOS   | `brew install ffmpeg` |
  | Windows | `winget install ffmpeg` or download from [ffmpeg.org](https://ffmpeg.org/download.html) and add to `PATH` |

  Verify after install: `ffmpeg -version`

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

# Install the EF Core CLI tool if not already installed
dotnet tool install --global dotnet-ef

# Apply migrations (creates the videos table, etc.)
dotnet ef database update --project src/DinoSplicer.Api --startup-project src/DinoSplicer.Api

# Add a new migration after changing an entity or DbContext
dotnet ef migrations add <MigrationName> --project src/DinoSplicer.Api --startup-project src/DinoSplicer.Api
```

**Note:** all contributors should use `postgres:18-alpine` for local development, to match what the integration tests use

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
