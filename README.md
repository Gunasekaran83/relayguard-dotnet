# RelayGuard

**Reliable webhook delivery, made observable.** An independently built ASP.NET Core example for software teams integrating systems that may be temporarily unavailable.

Imagine an order service that must notify an inventory system. A timeout does not tell the sender whether the receiver processed the message. RelayGuard makes that uncertainty explicit: accept an event once, deliver with a stable event ID, sign the exact body, retry transient failures and record delivery state.

## Architecture

```mermaid
flowchart LR
    Client -->|API key + idempotency key| API[ASP.NET Core API]
    API --> Queue[(Durable queue snapshot)]
    Queue --> Worker[Background delivery worker]
    Worker -->|HMAC SHA-256 signature| Receiver
    Receiver -->|HTTP status| Worker
    Worker -->|Delivered / Pending / DeadLetter| Queue
    Client -->|Status lookup| API
```

- .NET 10 / C# / ASP.NET Core minimal APIs, dependency injection and typed configuration
- API-key authentication; key and signing secret are distinct and supplied at runtime
- Exact-content idempotency with conflict detection
- HMAC-SHA256 signatures, signed timestamp, event UUID and event type; five-minute verification window
- Exponential backoff and bounded retries for 408, 429, 5xx, network failure or timeout
- Durable single-process queue with atomic snapshot replacement and recovery of interrupted sends
- Receiver deduplication example, unit-style checks, actual HTTP end-to-end smoke test and GitHub Actions CI

## Run locally

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). No paid services, database server, or external package dependencies are required for the example.

Set **different** locally generated secrets (each at least 24 characters). Examples below use obviously disposable values for local demonstration only, not production.

Bash:
```bash
export ASPNETCORE_URLS=http://127.0.0.1:5080
export Relay__ApiKey=local-demo-api-key-replace-me
export Relay__SigningKey=local-demo-signing-key-replace-me
export Relay__DemoReceiver=true
dotnet run --project src/RelayGuard
```

PowerShell:
```powershell
$env:ASPNETCORE_URLS = 'http://127.0.0.1:5080'
$env:Relay__ApiKey = 'local-demo-api-key-replace-me'
$env:Relay__SigningKey = 'local-demo-signing-key-replace-me'
$env:Relay__DemoReceiver = 'true'
dotnet run --project src/RelayGuard
```

The demo receiver is disabled by default. The configured delivery target defaults to the local receiver on port 5080. Do not expose the demo to the public internet.

In another terminal, submit a synthetic order event. The demo receiver returns HTTP 503 on the first two attempts, then accepts delivery.

```bash
curl -i http://127.0.0.1:5080/api/events \
  -H 'X-Api-Key: local-demo-api-key-replace-me' \
  -H 'Idempotency-Key: order-demo-001' \
  -H 'Content-Type: application/json' \
  -d '{"type":"order.created","payload":{"orderId":"DEMO-001","failUntilAttempt":2}}'
```

The API returns **202 Accepted** with an event ID. Repeat the same call to receive the same ID (200). Use the same key with a different payload and receive 409 Conflict.

```bash
curl -H 'X-Api-Key: local-demo-api-key-replace-me' \
  http://127.0.0.1:5080/api/events
```

Or get the status of an event by ID at `GET /api/events/{id}`. The response exposes delivery status, attempt count, last HTTP status and last error, not the raw payload.

| Endpoint | Purpose |
|---|---|
| GET /health | Basic liveness |
| POST /api/events | Accept an event |
| GET /api/events/{id} | Look up delivery status |
| GET /api/events?limit=25 | Recent deliveries (max 100) |

## Interactive dashboard

![Actual local dashboard with synthetic API test data](docs/dashboard.png)

Start the .NET app using the local commands above, then open **http://127.0.0.1:5080/** in your browser. Enter the API key you configured for that instance. The dashboard uses the same-origin API and keeps the key only in the current tab's memory. No frontend build, CDN, subscription or additional dependency is required.

Select a synthetic event scenario (immediate success, retry twice or exhaust retries), submit, and watch actual delivery status, HTTP responses and attempt counts. Re-submit unchanged content with the same idempotency key to demonstrate duplicate protection. The send control is enabled only when the local demo receiver is configured. Metrics cover up to 100 recent events, not a lifetime total. The API remains available independently of the dashboard.

## Testing

```bash
dotnet build tests/RelayGuard.Tests/RelayGuard.Tests.csproj -c Release
dotnet run --project tests/RelayGuard.Tests -c Release --no-build
python3 scripts/smoke.py
```

The first suite exercises signing, retry rules, concurrency, idempotency, recovery, and configuration. The smoke test starts the actual API on a free loopback port, uses synthetic events, verifies the successful retry sequence and dead-letter state, and restarts the process to confirm persistence. It needs Python 3.

## Delivery semantics and safety

This is a **reference implementation, not a production-ready hosted service**.

- Delivery is at-least-once: a crash between receiver acceptance and sender acknowledgement can produce a duplicate. Receiver-side durable idempotency is required for real business processing.
- The configured destination is server-side only, HTTPS required except loopback HTTP; redirects are disabled. In production use an approved hostname allowlist, DNS/network egress restrictions, verified TLS and external secret management.
- The local queue is a single-process JSON snapshot and is not designed for multiple replicas or high event volume. It stores payloads on disk in plain text. Do not send production or personal data. Use a database, retention limits, access controls, encryption and transaction-safe row locks/outbox for production.
- No claims of exactly-once delivery, guaranteed availability, rate limiting, multi-tenant isolation or full observability. The receiver demo's deduplication is in-memory; a production receiver must persist IDs atomically with business work.
- The retry cap is applied during normal processing; interrupted deliveries can be recovered and retried after a restart. A real queue should define an explicit recovery policy, provide replay operations, and honor Retry-After where appropriate.
- Configure the target and secrets for your own environment. The API has no endpoint that accepts a caller-controlled destination URL. No credentials or real employer data are included.

## Why this project

Reliable system-to-system integration benefits from explicit failure modes, secure defaults and verified recovery rather than just a happy-path API. This repository demonstrates those design decisions with a reproducible local test.
