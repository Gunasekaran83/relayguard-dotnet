# Architecture and design review

## Scenario

A service generates an event (an order created, invoice issued, or status changed) and another service needs to receive it. The systems do not always share a deployment lifecycle or network availability. RelayGuard accepts delivery requests and separates request acceptance from outbound transmission.

## State machine

| Current state | Trigger | Next state |
|---|---|---|
| None | Valid new event | Pending |
| Pending | Due event claimed | Sending |
| Sending | Receiver returns 2xx | Delivered |
| Sending | Transient error and retry budget remains | Pending |
| Sending | Permanent response or exhausted normal retry budget | DeadLetter |
| Sending | Process interruption | Pending on recovery |

The sender persists the same event UUID each time. A successful intake is not a successful delivery. Downstream handlers must enforce idempotency on their own data because the network cannot guarantee that the previous response was received.

## Walkthrough

1. Client submits an event with an authenticated request and idempotency key.
2. QueueStore locks its in-process snapshot, finds an existing key, detects mismatched content, or writes a new item. It commits the file before acknowledging acceptance.
3. DeliveryWorker claims one due event, records an attempt and sends the JSON with the event UUID, type, timestamp and HMAC-SHA256 signature. No destination is accepted from an API caller.
4. The receiver validates the signature and timestamp, then deduplicates by UUID. The sample receiver simulates a 503 for testing.
5. The worker persists status, last HTTP status and retry due time. Normal transient failure is retried at 2, 4, 8, 16 seconds with default settings, capped at 60 seconds. Permanent non-2xx responses become DeadLetter.

## Production evolution

The queue is a deliberately transparent single-process JSON snapshot. A database-backed implementation could use a table with a unique (tenant, idempotency_key) constraint; event UUID, type, payload or encrypted object reference, status, attempts, next_attempt_at, last_http_status, lease_until and audit timestamps. An index on (status, next_attempt_at) supports due work. Claiming must occur in a transaction (e.g. a short SQL Server UPDATE with appropriate locks), and leases must expire when a worker dies. A real system needs retention, quota, poison-message replay, dead-letter operations, delivery metrics/traces, authentication/authorization by tenant, and egress protections.

A transactionally committed outbox in the originating service closes the gap between its business transaction and preparing the outbound event. It should publish into a separate delivery service asynchronously rather than require the original business transaction to wait on remote HTTP.

## Interview discussion

- Why do we return 202 instead of 200 when the event is created?
- What is the difference between idempotent acceptance and exactly-once side effects?
- Why does an ambiguous timeout require a retry policy rather than a blind loop?
- What problem does HMAC address, and why are timestamp and event UUID signed?
- How would SQL Server row locking, a transactional outbox and leasing change this design?
- How can a receiver enforce deduplication atomically with its business update?

This design demonstrates the patterns, not a claim that the local snapshot meets enterprise throughput or disaster recovery requirements.
