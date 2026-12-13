# LedgerFlow

**An event-driven payments platform built on a double-entry ledger, in .NET 10.**

LedgerFlow moves money between accounts across independent services. It treats the hard parts of payments as first-class concerns: money is never created or lost, a retried request never charges twice, concurrent payments never overdraw an account, and a failure halfway through is always compensated.

![CI](https://github.com/ninoleladze/LedgerFlow/actions/workflows/ci.yml/badge.svg)

## Architecture

```mermaid
flowchart LR
    client([Client]) --> gw[Gateway<br/>YARP + rate limiting]
    gw --> pay[Payments API<br/>idempotency + saga]
    gw --> led[Ledger API<br/>double-entry]
    gw --> notif[Notifications API]

    pay <-->|commands & events| mq[(RabbitMQ)]
    led <-->|commands & events| mq
    notif <--|events| mq

    pay --- pdb[(payments db)]
    led --- ldb[(ledger db)]
    notif --- ndb[(notifications db)]

    pay & led & notif & gw -.->|OTLP traces| jaeger[Jaeger]
```

Each service owns its own PostgreSQL database and talks to the others only through messages.

| Service | Responsibility |
|---|---|
| **Gateway** | Single entry point (YARP reverse proxy), per-client token-bucket rate limiting, active health checks |
| **Payments** | Accepts payments with an `Idempotency-Key`, runs the payment **saga**, runs risk checks |
| **Ledger** | Accounts, **holds** and balanced **journal entries**, reconciliation and trial balance |
| **Notifications** | Turns payment outcomes into customer notifications (idempotent consumer) |

## The payment saga

```mermaid
stateDiagram-v2
    [*] --> AwaitingFunds: PaymentSubmitted / ReserveFunds
    AwaitingFunds --> AwaitingRiskCheck: FundsReserved / RiskCheckRequested
    AwaitingFunds --> Failed: FundsReservationFailed
    AwaitingRiskCheck --> AwaitingCapture: RiskCheckPassed / CaptureFunds
    AwaitingRiskCheck --> Compensating: RiskCheckRejected / ReleaseFunds
    AwaitingCapture --> Completed: FundsCaptured / PaymentCompleted
    AwaitingCapture --> Compensating: FundsCaptureFailed / ReleaseFunds
    Compensating --> Failed: FundsReleased / PaymentFailed
```

1. `POST /api/payments` stores the request and the `PaymentSubmitted` event **in one transaction** (transactional outbox), then returns `202 Accepted`.
2. The saga asks the Ledger to **hold** the funds. Available balance drops; booked balance does not.
3. A risk check runs (single-payment limit, velocity per account).
4. If it passes, the Ledger **captures** the hold as a balanced journal entry. If anything fails after the hold, the saga **compensates** by releasing it.

## Design decisions

| Problem | How LedgerFlow handles it |
|---|---|
| Money must never appear or vanish | Double-entry: every journal entry's postings sum to exactly zero, enforced in the domain and by DB check constraints. `GET /api/ledger/trial-balance` proves every currency sums to 0. |
| Client retries / network timeouts | `Idempotency-Key` header with a unique index and a SHA-256 hash of the request body. Same key + same body replays the original response (`Idempotent-Replayed: true`). Same key + different body returns `422`. |
| Dual-write (DB commit vs. message publish) | MassTransit **EF Core transactional outbox** in every service: state changes and outgoing messages commit atomically. |
| At-least-once delivery / duplicates | **Inbox** de-duplication on every consumer, plus business-level idempotency (unique hold per payment, unique journal entry per payment). The saga ignores late and duplicate events. |
| Concurrent payments from one account | Account rows are locked with `SELECT … FOR UPDATE` in a stable order (no deadlocks) under `READ COMMITTED`. Plus `xmin` optimistic concurrency as a second guard and a DB check constraint (`Balance - Held >= 0`). |
| Partial failure across services | Orchestrated saga with compensating actions (`ReleaseFunds`). |
| Knowing what happened | OpenTelemetry traces across HTTP → RabbitMQ → PostgreSQL in Jaeger, business metrics (`ledgerflow.payments.*`), health/readiness probes. |

## Tech stack

.NET 10 · ASP.NET Core minimal APIs · EF Core 10 + PostgreSQL 17 · MassTransit 8 + RabbitMQ 4 · YARP · OpenTelemetry + Jaeger · xUnit · Testcontainers · k6 · Docker Compose · GitHub Actions

## Run it

Requires Docker.

```bash
docker compose up --build
```

| URL | What |
|---|---|
| http://localhost:8080 | Gateway (use this for API calls) |
| http://localhost:5101/scalar · :5102/scalar · :5103/scalar | Interactive API docs per service |
| http://localhost:16686 | Jaeger: distributed traces |
| http://localhost:15672 | RabbitMQ management (guest / guest) |

### Try a payment

```bash
# open two accounts and fund one
ALICE=$(curl -s localhost:8080/api/accounts -H 'Content-Type: application/json' -d '{"ownerName":"Alice","currency":"GEL"}' | jq -r .id)
BOB=$(curl -s localhost:8080/api/accounts -H 'Content-Type: application/json' -d '{"ownerName":"Bob","currency":"GEL"}' | jq -r .id)
curl -s localhost:8080/api/accounts/$ALICE/deposits -H 'Content-Type: application/json' -d '{"amount":1000}'

# pay (run the same command twice: the second call is replayed, not charged again)
curl -i localhost:8080/api/payments -H 'Content-Type: application/json' -H 'Idempotency-Key: demo-1' \
  -d "{\"sourceAccountId\":\"$ALICE\",\"destinationAccountId\":\"$BOB\",\"amount\":250,\"currency\":\"GEL\"}"

curl -s localhost:8080/api/accounts/$BOB
curl -s localhost:8080/api/notifications?accountId=$BOB
curl -s localhost:8080/api/ledger/trial-balance
```

## Tests

```bash
dotnet test
```

- **Unit tests** (no infrastructure needed): ledger invariants, holds, risk rules, idempotency hashing, and every saga path using MassTransit's in-memory test harness.
- **Integration tests** start real PostgreSQL and RabbitMQ containers with Testcontainers and run the services in-process:
  - end-to-end payment with a balanced ledger
  - idempotent replay and key reuse with a different body
  - insufficient funds
  - risk rejection with compensation
  - **20 concurrent payments against one account**: exactly 10 succeed, the account never goes negative, and the cached balances reconcile with the postings.

The integration tests skip automatically when Docker isn't available. CI always runs them.

### Load test

```bash
docker compose up -d --build
k6 run loadtest/payments.js                  # 50 virtual users for 1 minute
k6 run -e VUS=200 -e DURATION=2m loadtest/payments.js
```

At the end, the script checks that the ledger still balances to zero.

## Project layout

```
src/
  BuildingBlocks/
    LedgerFlow.Contracts         message contracts shared by services
    LedgerFlow.ServiceDefaults   OpenTelemetry, health checks, MassTransit + outbox, EF setup
  Services/
    Ledger/        accounts, holds, journal entries, consumers
    Payments/      idempotent API, saga state machine, risk check
    Notifications/ outcome notifications
  Gateway/         YARP reverse proxy
tests/
  LedgerFlow.UnitTests
  LedgerFlow.IntegrationTests
loadtest/          k6 scenario
```
