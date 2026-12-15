# NovaTech E-Commerce — Production Microservices Portfolio Project

A full-stack, event-driven e-commerce system built with **.NET 10**, **YARP API Gateway**, **Angular 21**, **RabbitMQ**, and **SQL Server** (Database-per-Service).

---

## Architecture

```mermaid
flowchart LR
    UI["Angular 21 Storefront (:4200)"] --> GW["ApiGateway / YARP (:5100)"]
    GW --> US["UserService -> UsersDb"]
    GW --> IS["InventoryService -> InventoryDb"]
    GW --> OS["OrderService -> OrdersDb"]
    GW --> NS["NotificationService -> NotificationsDb"]
    OS -- "CircuitBreaker -> Retry -> Timeout" --> US
    OS -- "Saga Reserve / Release" --> IS
    OS -- "Transactional Outbox Worker" --> MQ["RabbitMQ (ecommerce.events)"]
    MQ -- "order.#" --> NS
```

---

## Implemented Distributed Systems Patterns

| Pattern | Where Implemented | What It Solves |
| :--- | :--- | :--- |
| **API Gateway (YARP)** | `src/ApiGateway/Program.cs` | Single public entry point (`:5100`), routing, CORS, `X-Correlation-Id` stamping. |
| **Database-per-Service** | 4 isolated SQL Server DBs (`UsersDb`, `InventoryDb`, `OrdersDb`, `NotificationsDb`) | Zero schema coupling; independent persistence & atomic `ExecuteUpdateAsync` stock reservation. |
| **Snapshot Pattern** | `src/OrderService/Data/OrdersDbContext.cs` | Orders snapshot `CustomerName`, `CustomerEmail`, `ProductName`, `UnitPrice` at purchase time. |
| **Resilience Pipeline** | `src/OrderService/Program.cs` | `CircuitBreaker` (50% ratio, 15s break) $\rightarrow$ `Retry` (Exponential + Jitter) $\rightarrow$ `Timeout` (1.5s). |
| **SQL Idempotency + Race Lock** | `OrdersDb.IdempotencyKeys` | Atomic PK claim (`InProgress` $\rightarrow$ `Completed`) blocks concurrent retries (`409`) & replays saved orders (`X-Idempotent-Replay: true`). |
| **Transactional Outbox + Inbox** | `OutboxPublisherWorker.cs` & `OrderEventsConsumer.cs` | Guarantees at-least-once RabbitMQ delivery (`OutboxMessages`) + exactly-once consumption (`InboxMessages`). |
| **Saga Orchestration + Compensation** | `POST /orders` + `InventoryService` | Reserves stock, runs payment authorization, and automatically releases reserved stock (`+Quantity`) & cancels order if payment declines (`> $5,000`). |
| **End-to-End Correlation IDs** | `CorrelationIdHandler` + Middleware + RabbitMQ headers | Traces a single checkout across Angular $\rightarrow$ Gateway $\rightarrow$ 4 backend services & async workers. |

---

## Quick Start

1. Configure your SQL Server connection credentials in `.env` (see `.env.example`).
2. Start all 7 containers (`frontend`, `api-gateway`, `user-service`, `inventory-service`, `order-service`, `notification-service`, `rabbitmq`):
   ```bash
   docker compose up --build -d
   ```
3. Open:
   - **Storefront UI:** http://localhost:4200
   - **API Gateway:** http://localhost:5100/health
   - **RabbitMQ Management UI:** http://localhost:15672 (`guest` / `guest`)

---

## 3-Minute Live Interview Demo Script

1. **Happy Path + Snapshot + Outbox/Inbox:** Buy a `ProBook Ultra 16"` in the Storefront $\rightarrow$ open **Orders & Emails** to show `Confirmed` order in `OrdersDb` and async email delivered via RabbitMQ into `NotificationsDb` with matching `CorrelationId`.
2. **Saga Rollback:** Buy the `Enterprise AI Workstation ($5,499)` (exceeds `$5,000` limit) $\rightarrow$ watch stock reserve & roll back automatically while the order lands as `Cancelled` and triggers an `order.cancelled` email.
3. **Idempotency Deduplication:** Click **"Retry Same Idempotency-Key"** on the checkout receipt, or run **"Fire 3x Parallel Requests"** in **Architecture Lab** $\rightarrow$ see `409 Conflict` race blocking and `X-Idempotent-Replay: true`.
4. **Resilience & Chaos:** In **Architecture Lab**, toggle `UserService` to `Flaky` (self-heals via Jitter Retries), `Slow` (1.5s Timeout cuts off 5s hang), and `Fail` (trips Circuit Breaker `OPEN` for `0ms` fast-fail).
