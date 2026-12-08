# PlantWatch

Small factories lose a large share of their capacity to causes nobody measures: a press that
idles for six minutes between orders, a lathe running fifteen percent below its rated cycle
time, a packaging line quietly scrapping one piece in twenty. The large plants solve this with
MES platforms costing six figures. The small ones write it on a clipboard, if at all.
PlantWatch is the smallest honest version of the measurement: machines publish telemetry over
MQTT, the server stores it as a time series and computes OEE — availability, performance,
quality — and exposes it over a REST and realtime API that a dashboard can read. It runs end to
end on a laptop with no hardware attached.

## Architecture

```mermaid
flowchart LR
    subgraph plant["Plant floor"]
        PLC["PLC / ESP32 gateway"]
        SIM["PlantWatch.Simulator<br/>(synthetic telemetry)"]
    end

    BROKER["Mosquitto<br/>MQTT broker"]

    subgraph host["PlantWatch.Api — single ASP.NET Core host"]
        INGEST["MqttIngestionService<br/>BackgroundService (transport)"]
        PIPE["Integration pipeline<br/>adapters · translators · router"]
        APP["Application layer<br/>OeeQueryService · MachineQueryService"]
        DOMAIN["Domain<br/>OeeCalculator (pure)"]
        REST["Minimal API endpoints"]
        HUB["SignalR hub<br/>/hubs/telemetry"]
    end

    DB[("PostgreSQL 16<br/>machines · sensor_readings · stop_events")]
    NGINX["nginx<br/>static bundle + /api, /hubs proxy"]
    GW["PlantWatch.Gateway (YARP)<br/>routing · rate limiting · health"]
    WEB["Angular dashboard<br/>(browser)"]

    PLC -->|"plantwatch/{code}/telemetry"| BROKER
    SIM -->|"plantwatch/{code}/telemetry<br/>plantwatch/{code}/modbus"| BROKER
    BROKER -->|subscribe| INGEST
    INGEST -->|InboundMessage| PIPE
    PIPE -->|persist| DB
    PIPE -->|ITelemetryBroadcaster| HUB
    REST --> APP
    APP --> DOMAIN
    APP -->|repositories| DB
    WEB -->|"HTTP /api"| NGINX
    WEB -->|"WebSocket /hubs"| NGINX
    NGINX --> GW
    GW -->|"/api (v1, v2)"| REST
    GW -->|"/hubs"| HUB
```

The dependency direction is inward: `Api` → `Infrastructure` → `Application` → `Domain`, and
`Domain` references nothing at all. Ingestion lives in the API host for v1 and depends only on
Application interfaces, so it can be extracted into a worker without a redesign — see
[ADR 0002](docs/adr/0002-single-host-vs-separate-worker.md).

### API gateway

Every HTTP request reaches the API through **PlantWatch.Gateway**, a YARP reverse proxy that owns
the edge concerns: config-driven **routing** (`/api`, `/hubs`, `/swagger`, `/health/api`),
**rate limiting** (a per-IP fixed window on everything, plus a per-client token bucket on `/api`,
answering `429` with `Retry-After`), and **health** (`/health/live` for the process, `/health`
for readiness, driven by YARP's active probing of the API). The API itself is **versioned**:
`/api/v1/…` and `/api/v2/…`, or `X-Api-Version` / `?api-version=` on the original paths, which
default to v1. See [ADR 0007](docs/adr/0007-api-gateway-rate-limiting-and-versioning.md).

### Integration pipeline

Between the broker and the database sits a small pipeline built from *Enterprise Integration
Patterns*: a **protocol adapter** per wire format decodes the raw message, a **message
translator** maps it to one **canonical model** (`CanonicalTelemetry`), and a **content-based
router** sends it to ingestion — or to a **dead-letter channel**, with a reason, when it cannot be
processed. Two adapters ship: the JSON contract from ADR 0004 and a simulated **Modbus gateway**
that forwards raw "read holding registers" frames. The MQTT service is only a transport; adding
a protocol is one adapter and one translator. See
[ADR 0006](docs/adr/0006-integration-patterns-adapters-translator-router.md).

## Run it in 2 minutes

Requires Docker and Docker Compose. Nothing else — no .NET SDK, no database, no broker, no
machine.

```bash
git clone https://github.com/Pemonition/plantwatch.git
cd plantwatch
docker compose up --build        # add -d to get your terminal back
```

Before starting, copy `.env.example` to `.env` and replace `JWT_SIGNING_KEY` with a unique random
value of at least 32 bytes. Keep `.env` local; never commit it. Telemetry API and SignalR routes now
require a signed JWT from an identity provider configured with the same issuer, audience and signing
key. This repository validates tokens but does not create accounts or issue tokens. Until an identity
provider and dashboard sign-in flow are connected, the dashboard shell loads but its telemetry
requests are expected to return `401`.

That starts six containers: the Mosquitto broker, PostgreSQL, the API (which applies its
migrations and seeds three demo machines), the YARP API gateway in front of it, the simulator
publishing telemetry for all three every five seconds, and the Angular dashboard served by nginx.
`docker compose ps` should show `mosquitto`, `postgres`, `api`, `gateway` and `web` as `healthy`
within about a minute, and `simulator` as `running` — it has no health check because it exposes
no port to probe.

Then:

- **Dashboard** — <http://localhost:8080> — the plant overview: one card per machine with its
  OEE, the three factors behind it, and a live indicator that updates as telemetry arrives.
- **Swagger UI** — <http://localhost:8080/swagger>
- **Health** — <http://localhost:8080/health> (gateway readiness: 200 only while the API is routable)
- **Machines** — <http://localhost:8080/api/machines> (v1) or <http://localhost:8080/api/v2/machines> (v2); requires a bearer token with the `operator`, `supervisor` or `admin` role
- **Raw telemetry** — <http://localhost:8080/api/machines/PRESS-01/readings?take=20>
- **OEE over the last five minutes** —
  `curl "http://localhost:8080/api/machines/PRESS-01/oee?from=$(date -u -d '-5 min' +%FT%TZ)&to=$(date -u +%FT%TZ)"`

The dashboard container owns port 8080 and proxies `/api`, `/hubs`, `/health` and `/swagger` to
the gateway, which forwards them to the API over the compose network, so every URL above works
through it and the browser never makes a cross-origin request. The gateway is also published on
<http://localhost:5000>, and the API directly on <http://localhost:5080> if you want it without
either proxy.

To watch the rate limiter work, burst past the token bucket (40 requests, refilled at 20/s). Set
`AUTH_TOKEN` to a valid token from the configured identity provider first:

```bash
for i in $(seq 1 100); do
  curl -s -o /dev/null -w '%{http_code}\n' -H "Authorization: Bearer $AUTH_TOKEN" -H 'X-Client-Id: demo' http://localhost:5000/api/machines &
done | sort | uniq -c    # roughly 40+ answered 200, the rest 429
```

Give it two or three minutes of simulator output first. And pass `from`/`to` on a fresh stack:
`/oee` with no window defaults to the last eight hours — one shift — so a container started five
minutes ago has five minutes of run time against eight hours of planned time, and availability
comes back near zero. That is the arithmetic being right, not the system being broken, but it
reads alarmingly on a first run.

Over a window the stack has actually been up for, the three factors land where a healthy
simulated plant should: availability 0.92-0.99, performance 0.86-0.94, quality 0.88-0.98.

Watching the MQTT traffic directly, which is often the fastest way to understand the system:

```bash
docker exec -it plantwatch-mosquitto mosquitto_sub -t 'plantwatch/#' -v
```

Running from source instead, with only the infrastructure in Docker:

```bash
docker compose up -d mosquitto postgres
dotnet run --project src/PlantWatch.Api
dotnet run --project src/PlantWatch.Gateway       # optional: the gateway on http://localhost:5000
dotnet run --project tools/PlantWatch.Simulator   # in a second terminal
cd web && npm ci && npm start                     # in a third, on http://localhost:4200
```

The `Development` settings point at `localhost` for both the broker and the database, so this
works with no further configuration. The dashboard's development environment file points at the
API on :8080, which the API's existing CORS policy already allows — see
[`web/README.md`](web/README.md).

## API

| Method | Endpoint | Description |
| --- | --- | --- |
| `GET` | `/health` | On the API: liveness. On the gateway: readiness — `503` when no API instance is healthy. |
| `GET` | `/health/live` | Gateway liveness: the process is up. Never rate limited. |
| `GET` | `/health/api` | Gateway route to the API's own `/health`. |
| `GET` | `/api/machines` | v1: lists monitored machines (code, name, ideal cycle time) as a bare array. **Deprecated.** |
| `GET` | `/api/v2/machines` | v2: the same machines in an envelope, `{ "items": [...], "count": n }`. |
| `GET` | `/api/machines/{code}/oee?from=&to=` | Availability, performance, quality and OEE for a period, with the raw counters they were derived from. Defaults to the last 8 hours — one shift. Returns `404` for an unknown code. |
| `GET` | `/api/machines/{code}/readings?take=` | Most recent telemetry samples, newest first. `take` defaults to 100 and is capped at 500. |
| `GET` | `/` | The dashboard, served by nginx from the `web` container. |
| `WS` | `/hubs/telemetry` | SignalR hub. Requires a bearer token with `operator`, `supervisor` or `admin` role. Emits a `reading` event per ingested sample. A new connection receives every machine; `SubscribeToMachine(code)` narrows it to the machines asked for, and `UnsubscribeFromMachine(code)` on the last one returns it to the full stream. Each reading reaches a connection exactly once either way. |

All machine, OEE and readings endpoints require one of the three telemetry roles. Those roles have
the same read-only permissions in this phase because no machine-control or configuration endpoints
exist yet. Health probes remain public. See [ADR 0008](docs/adr/0008-jwt-telemetry-authorization.md).

**Versioning.** Every `/api/machines…` route is also served at `/api/v1/machines…` and
`/api/v2/machines…`. On the unversioned paths the version comes from the `X-Api-Version` header or
the `api-version` query string, and defaults to `1.0`, so existing clients are unaffected. Every
response carries `api-supported-versions` and `api-deprecated-versions`. Only the machine list
changed in v2; OEE and readings are identical in both. Swagger has one document per version.

**Rate limits (gateway).** Every proxied request counts against a fixed window per client IP
(600/min by default). `/api` requests also draw from a token bucket per client — the
`X-Client-Id` header, or the IP without one — of 40 tokens refilled at 20/s. Over either limit
the gateway answers `429` with `Retry-After` and a problem-details body, and the API never sees
the request. Limits are configuration (`RateLimiting` section).

Telemetry is ingested from MQTT, not posted over HTTP. The topic and payload contract is
specified in [ADR 0004](docs/adr/0004-mqtt-topic-and-payload-contract.md):

```
topic:   plantwatch/{machineCode}/telemetry
payload: {"machineCode":"PRESS-01","timestamp":"2026-10-01T12:00:05Z",
          "piecesProduced":4,"rejectedPieces":1,"isRunning":true}
```

A second, binary contract is accepted from Modbus gateways
([ADR 0006](docs/adr/0006-integration-patterns-adapters-translator-router.md)) — the simulator
publishes `PACK-03` this way in Compose (`SIMULATOR_MODBUS_MACHINES` to change it):

```
topic:   plantwatch/{machineCode}/modbus
payload: [unitId][0x03][byteCount][HR0..HR4, 16-bit big-endian]
         HR0-HR1 Unix timestamp (0 = use receipt time) · HR2 pieces · HR3 rejects · HR4 bit 0 = running
```

Messages that cannot be processed — unknown topic, malformed JSON, a Modbus exception response,
no machine code, an unknown machine with auto-registration off — are logged as dead letters with
the stage and reason.

## How the OEE math works

OEE answers one question: of the time a machine was supposed to be making good parts at full
speed, what fraction did it actually deliver? It is the product of three independent factors,
each a ratio in `[0, 1]`.

| Factor | Formula | What it loses |
| --- | --- | --- |
| Availability | `runTime / plannedProductionTime` | Breakdowns, changeovers, waiting for material or operators. |
| Performance | `(idealCycleSeconds × totalPieces) / runTime` | Running below the rated cycle time, and micro-stops too short to log. |
| Quality | `goodPieces / totalPieces` | Scrap and rework. |
| **OEE** | `availability × performance × quality` | — |

The product, not the average. A plant that is excellent at two factors and poor at the third
still has a problem, and averaging would hide it.

Worked example — one 8-hour shift, 7 hours producing, 60-second rated cycle, 400 pieces of
which 8 were scrapped:

```
availability = 420 / 480                 = 0.875
performance  = (60 × 400) / (420 × 60)   = 0.952
quality      = 392 / 400                 = 0.980
oee          = 0.875 × 0.952 × 0.980     = 0.817   (81.7%)
```

That case is asserted as a test in
[`OeeCalculatorTests`](tests/PlantWatch.Domain.Tests/Oee/OeeCalculatorTests.cs).

Two rules are enforced in `OeeCalculator`, and both are deliberate:

- **Any division by a non-positive denominator yields `0`, not an exception and not `NaN`.** A
  shift with no planned production time is a reporting gap. A dashboard that returns `500`
  because of one is worse than one that shows a gap.
- **Every factor is clamped to `[0, 1]`.** A value above 100% never means a machine exceeded
  physics; it means an input is wrong — usually an ideal cycle time entered slower than the
  machine really runs, or overtime booked against an unchanged plan. A dashboard showing 128%
  performance destroys trust in every other number on the page.

Turning raw samples into those five inputs is the job of `OeeQueryService`, and it is kept
separate from the calculator on purpose: the arithmetic must be provably correct, while the
aggregation involves judgement about imperfect field data. For example, a sample's state is
credited forward only up to five minutes, so a gateway that went offline for an hour is not
counted as production.

## Project layout

```
PlantWatch.sln
├── src/
│   ├── PlantWatch.Domain          Entities, OEE value objects, pure OeeCalculator. Zero dependencies.
│   ├── PlantWatch.Application     Repository interfaces, DTOs, use-case services, MQTT contract,
│   │                              integration pipeline (adapters, translators, router).
│   ├── PlantWatch.Infrastructure  EF Core + Npgsql, migrations, repositories, MQTT ingestion, options.
│   ├── PlantWatch.Api             Minimal API endpoints (versioned), SignalR hub, DI wiring, Dockerfile.
│   └── PlantWatch.Gateway         YARP reverse proxy: routing, rate limiting, health. Dockerfile.
├── tools/
│   └── PlantWatch.Simulator       Publishes synthetic telemetry for 3 machines (JSON or Modbus frames).
├── tests/
│   ├── PlantWatch.Domain.Tests    xUnit coverage of the OEE calculation.
│   ├── PlantWatch.Application.Tests  Adapters, translators, router and pipeline, on in-memory doubles.
│   └── PlantWatch.Api.Tests       Gateway routing, 429s, health and API version selection, hosted in
│                                  memory with WebApplicationFactory (no Docker).
├── infra/mosquitto/               Broker configuration (anonymous; development only).
├── docs/
│   ├── adr/                       Architecture decision records.
│   └── learning-log.md            Where prior coursework is actually applied here.
├── web/                           Angular 22 dashboard: standalone components, signals,
│                                  SignalR client, nginx Dockerfile. See web/README.md.
└── docker-compose.yml             Broker, database, API, gateway, simulator, dashboard.
```

Build and test locally with the .NET 9 SDK and Node 22.22.3 or newer:

```bash
dotnet build
dotnet test

cd web && npm ci && npm test && npm run build
```

CI runs both halves on every push and pull request: restore/build/test for .NET, and
install/lint/test/build for the dashboard, with the front-end tests running headless on jsdom
([`.github/workflows/ci.yml`](.github/workflows/ci.yml)).

## Roadmap

**Phase 1 — telemetry and OEE (current).** MQTT ingestion, time-series storage, OEE over an
arbitrary period, REST and realtime API, simulator, containerised stack.

**Phase 2 — Angular dashboard (current).** Plant overview with live machine cards, per-machine
detail with a period selector and a production chart, realtime over SignalR, served same-origin
behind nginx. Documented in [`web/README.md`](web/README.md); the choices behind it are in
[ADR 0005](docs/adr/0005-dashboard-stack-and-delivery.md). The stop timeline is still outstanding
— it needs `StopEvent` records derived from reading gaps, which the ingestion side does not
produce yet.

**v2 · integration patterns.** Protocol adapters (JSON and a simulated Modbus gateway), a
message translator to a canonical model, content-based routing and a dead-letter channel —
[ADR 0006](docs/adr/0006-integration-patterns-adapters-translator-router.md).

**v2 · API gateway.** YARP reverse proxy with config-driven routing, a per-IP fixed window and a
per-client token bucket (`429` + `Retry-After`), active/passive health checks behind a readiness
endpoint, and URL/header/query API versioning with v1 deprecated —
[ADR 0007](docs/adr/0007-api-gateway-rate-limiting-and-versioning.md).

**Phase 3 — natural-language queries over telemetry.** "Which machine lost the most time last
week, and to what?" translated into a bounded query over the same repositories, with the
generated query and the rows it returned shown alongside the answer. The point is to make the
data reachable by the person who runs the factory rather than only by whoever can write SQL —
which means the answer has to be auditable, not just fluent.

Also tracked, unscheduled: deriving `StopEvent` records from reading gaps, retention and
downsampling (see [ADR 0003](docs/adr/0003-postgres-timescale-for-telemetry.md)), per-machine
MQTT authentication, and authentication on the API.

## Why this project exists

I spent years as an electrician and on factory floors before moving into software, and the OEE
problem is one I have watched go unmeasured in person; this is the project where that background
and the .NET work meet, built to the standard I would want to be held to.

## License

MIT — see [LICENSE](LICENSE).
