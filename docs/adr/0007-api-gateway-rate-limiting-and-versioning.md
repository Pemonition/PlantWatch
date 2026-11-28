# 7. API gateway with YARP, per-client rate limiting and API versioning

- Status: accepted
- Date: 2026-11-27

## Context

Until now the only thing in front of the API was the dashboard's nginx (ADR 0005), whose job is
to put the static bundle and the API on one origin. Nothing limited how fast a client could call
the API, nothing could tell an orchestrator whether the API was actually routable, and the HTTP
contract had no version: the first change to a response shape would break every client at once,
the dashboard included.

The forces:

- **Edge concerns should not live in the API.** Rate limits, routing to more than one instance
  and readiness are properties of the entry point, and they should keep working when the API is
  scaled out or split (the worker split anticipated in ADR 0002).
- **One request from a dashboard is not the same as one request from a script.** The dashboard
  loads several panels at once (a burst) and then polls slowly; a runaway script sends a steady
  flood. A single fixed limit either throttles the dashboard or lets the script through.
- **Rate limiting must not be dodgeable for free.** A limit keyed only on a header the client
  chooses is a suggestion.
- **Existing clients must keep working.** The Angular dashboard calls `/api/machines` and expects
  a bare array.
- **Tests run without Docker** (ADR 0006 kept that true; Docker is not available on every
  machine this project is built on). Gateway behaviour — including `429` under load — has to be
  provable in memory.

## Decision

### 1. A YARP gateway as its own host: `src/PlantWatch.Gateway`

A separate ASP.NET Core project running [YARP](https://microsoft.github.io/reverse-proxy/). It
references no other project in the solution: it talks to the API over HTTP only, exactly as it
does between containers.

- **Routing is configuration** (`ReverseProxy` section): `/api/{**}` (rate limited), `/hubs/{**}`
  (SignalR, WebSockets pass through), `/swagger/{**}`, and `/health/api`, rewritten to the API's
  `/health`. Anything else is a `404` from the gateway and never reaches the API.
- **One cluster, `plantwatch-api`**, round robin, with **active health checks** (probe `/health`
  every 10 s, `ConsecutiveFailures`) and **passive health checks** (`TransportFailureRate`).
  `AvailableDestinationsPolicy` is set explicitly to `HealthyAndUnknown`: with every destination
  unhealthy the gateway answers `503` itself rather than "panic" forwarding to a dead instance.
- **Health endpoints**: `/health/live` (the process is up) and `/health` (readiness). Readiness
  reads YARP's own destination state through `IProxyStateLookup` instead of calling the API a
  second time, so the readiness answer and the routing decision cannot disagree. Neither health
  endpoint is rate limited — throttling a probe turns load into a restart loop.
- **Compose**: nginx now proxies to `gateway:8080` instead of `api:8080`, so every browser request
  passes the limiter. The gateway is also published on `:5000` for direct use.

### 2. Two rate limiters, built on ASP.NET Core's rate-limiting middleware

YARP has no limiter of its own; a route names a policy (`"RateLimiterPolicy"`) from
`Microsoft.AspNetCore.RateLimiting`.

| Limiter | Partition | Applies to | Default | Job |
|---|---|---|---|---|
| Fixed window (global limiter) | client IP | every proxied request | 600 / minute | Abuse ceiling. Cannot be dodged by changing a header. |
| Token bucket (`per-client-token-bucket`) | `X-Client-Id` header, else client IP | `/api/**` | 40 tokens, +20 / s | Fair share. Absorbs a dashboard's burst, caps the sustained rate. |

- Queue limit is 0 on both: a throttled client gets an immediate answer instead of holding a
  connection open on the gateway.
- A rejection is `429 Too Many Requests` with `Retry-After` (whole seconds, rounded up) and an
  RFC 9457 `application/problem+json` body, and is logged with the client address and path.
- Client ids longer than 64 characters are ignored (treated as absent), so a client cannot grow
  the partition table without bound with huge random values. Rotating short ids still creates
  partitions, which is exactly why the per-IP window sits on top.
- Limits are bound from the `RateLimiting` section with validation on start.
- **Forwarded headers.** Behind nginx the gateway's TCP peer is nginx, which would put every
  browser in one IP partition. `Gateway:TrustForwardedHeaders` (on in Compose, off by default)
  makes the gateway take the client address from `X-Forwarded-For` (one hop). The trade-off is
  written down rather than hidden: with it on, a caller that reaches the gateway's published port
  directly can choose its own address. In a real deployment the gateway port is not published and
  `KnownProxies` is set to the proxy's address.

### 3. API versioning in the API, with `Asp.Versioning`

Versions are a property of the contract, so they live with the endpoints, not in gateway path
rewrites. `Asp.Versioning.Http` (+ `Asp.Versioning.Mvc.ApiExplorer` for OpenAPI):

- **Selection**: URL segment (`/api/v2/machines`), `X-Api-Version` header or `api-version` query
  string. Unversioned requests are assumed to be **1.0**, so the dashboard and any v1 client keep
  working byte for byte.
- **v2's only change** is the machine list: a bare array becomes `{ "items": [...], "count": n }`.
  A JSON array at the root cannot grow; an envelope can take paging or plant metadata later
  without another breaking change. OEE and readings serve both versions unchanged.
- **Lifecycle**: v1 is declared **deprecated**. Every response reports `api-supported-versions`
  and `api-deprecated-versions`, so a client can find out it is on borrowed time from any call.
  No sunset date is set — that is a product decision, not an architectural one.
- An unsupported version in the path is `404` (that address does not exist); in the header or
  query it is `400`.
- Swagger has one document per version (`/swagger/v1/swagger.json`, `/swagger/v2/swagger.json`);
  the unversioned aliases are excluded from both so each operation is listed once.

### 4. Tests in memory (`tests/PlantWatch.Api.Tests`)

Both hosts run under `WebApplicationFactory`. The gateway's `IForwarderHttpClientFactory` is
replaced with one that returns the downstream `TestServer`'s handler, so a request crosses the
real rate limiter, route matching, transforms and forwarder without a socket. The downstream is
either an echo host (to assert exactly what was forwarded) or the real API host with in-memory
repositories and the MQTT subscriber removed (to prove version selection survives the hop).
The `429` tests fire 50 concurrent requests and assert the exact admitted count.

## Deviations from the v2 plan

- The plan's done criterion says "429 under load test". There is no separate load-test tool
  (k6, bombardier) in the repository: the concurrent xUnit tests are the load test, and they run
  in CI. The README shows a `curl` burst for a manual check against Compose.
- Versioning is implemented in the API, not in the gateway, for the reason in §3. The gateway
  forwards paths and headers untouched, which a test asserts.
- The Compose wiring and the gateway Dockerfile were written but **not run**: Docker was
  unavailable when this was built. Everything else was verified with `dotnet test`.

## Alternatives considered

- **nginx `limit_req` in the existing proxy.** No per-client identity beyond the address, no token
  bucket semantics, configuration that cannot be unit-tested, and it ties limits to the dashboard
  container. Rejected.
- **Ocelot.** Mature, but in maintenance mode, and its rate limiting is a home-grown counter
  rather than `System.Threading.RateLimiting`. YARP is Microsoft's supported proxy and composes
  with the standard middleware.
- **Rate limiting inside the API.** Works for one instance; with several instances each would
  enforce its own copy of the limit. The gateway is the one place every request passes.
- **Versioning by gateway path rewrite** (`/api/v2/x` → a second API deployment). Right for
  running two API builds side by side, overkill for one codebase that serves both versions.
- **Media-type versioning** (`Accept: application/vnd.plantwatch.v2+json`). Purest REST, least
  discoverable for a reviewer with a browser or `curl`.

## Consequences

- One more container and one more hop (sub-millisecond on the compose network). In exchange, the
  API can be scaled out by adding destinations to configuration.
- Limits are **per gateway instance**, held in memory. Scaling the gateway out multiplies the
  effective limit by the instance count; a shared store (Redis) is the fix when that matters.
- Client identity is an unauthenticated header for now. The v2 auth phase (JWT) replaces it with the
  token's subject, at which point the token bucket becomes per user and the header goes away.
- The dashboard still calls v1. Moving it to v2 is a small follow-up and the precondition for
  ever removing v1.
- SignalR negotiation counts against the per-IP window but not the token bucket; an established
  WebSocket is one request, however long it lives.
