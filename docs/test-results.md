# Local verification

Tested with .NET SDK 10.0.405 in a Linux sandbox, synthetic data only.

- Release build: succeeded with 0 warnings and 0 errors.
- Six automated checks: signing and tamper detection (including event type), retry policies, idempotency, interrupted-send recovery, concurrent enqueue, endpoint configuration.
- Actual HTTP smoke test: API authentication, acceptance, idempotency conflict, signed successful third attempt, dead-letter after three transient failures, persistent terminal statuses after process restart.

CI is configured to repeat these checks. A hosted GitHub Actions run has not been executed yet.
