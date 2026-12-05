# Payments Module & Stripe Checkout Integration

## 1. Architecture Overview

The **Payments** bounded context is implemented as a dedicated 5-layer module within the `NorthStarRebuilt` Modular Monolith (`.NET 10` / ASP.NET Core / EF Core / SQL Server):

| Project | Responsibility |
| --- | --- |
| `NorthStar.Domain.Payments` | `Payment` aggregate root, `PaymentStatus`, `PaymentId`, `Currency` (0/2/3-decimal minor-unit conversion), `Money`, and payment domain events. Zero framework or Stripe dependencies. |
| `NorthStar.Application.Payments` | CQRS commands/queries (MediatR + FluentValidation), provider-agnostic `IPaymentGateway`, `IOrderPaymentInfoProvider`, cross-module `IPaymentsService`, and `Payment*IntegrationEvent` contracts. Zero Stripe SDK types. |
| `NorthStar.Persistence.Payments` | `PaymentsDbContext` (`payments` SQL schema), EF Core configurations, repositories, unit of work, `ProcessedWebhookEventStore`, and transactional outbox (`payments.OutboxMessages`). |
| `NorthStar.Infrastructure.Payments` | **`StripePaymentGateway`** (`Stripe.net` `53.2.0` using injected `IStripeClient` — no deprecated global `StripeConfiguration.ApiKey`), `StripeOptions`, `PaymentsOutboxProcessor`, `PaymentsOutboxBackgroundService`, and SQL Server migrations (`dbo.__PaymentsMigrationsHistory`). |
| `NorthStar.Api.Payments` | `PaymentsController` (authenticated payment & read-only session status endpoints) and `StripeWebhooksController` (`POST /api/payments/webhooks/stripe` with raw body + `Stripe-Signature` verification). |

### Module Communication & Decoupling
- **Checkout / Orders → Payments (Synchronous):** `NorthStar.Application.Orders` references only `NorthStar.Application.Payments` contracts (`IPaymentsService`). When `Payments:Provider` is set to `"Stripe"`, `PaymentsModuleOrderGatewayAdapter` routes order payment initiation, cancellation/session expiration, and refunds to the `Payments` module. `Orders` never references `Stripe.net`.
- **Payments → Orders (Asynchronous via Transactional Outbox):** Webhook state transitions persist the `Payment` update, `payments.ProcessedWebhookEvents` deduplication row, and `payments.OutboxMessages` entry in one atomic `PaymentsDbContext` transaction. `PaymentsOutboxProcessor` flushes integration events (`PaymentSucceededIntegrationEvent`, `PaymentFailedIntegrationEvent`, `PaymentExpiredIntegrationEvent`, `PaymentRefundedIntegrationEvent`) immediately post-commit (with background worker retry fallback), and `PaymentEventHandlers` in `Orders` updates `Order` status and fulfills/releases `Inventory` reservations.
- **Server-Side Order Validation without Circular References:** `NorthStar.Application.Payments` defines `IOrderPaymentInfoProvider`, which `NorthStar.Application.Orders` implements using `IOrderReadRepository`. Payable amounts are always computed from trusted server-side order data and never accepted from the frontend.

---

## 2. Payment Lifecycle & State Machine

```
Pending ──(checkout.session.completed, payment_status="paid")──► Succeeded ──(refund / charge.refunded)──► Refunded
   │                                                                 ▲
   ├──(checkout.session.completed, payment_status="unpaid")──► Processing ──(async_payment_succeeded)────┘
   │                                                                 │
   │                                                                 └──(async_payment_failed)──► Failed
   ├──(checkout.session.expired)──► Expired (Order Cancelled, Stock Released)
   ├──(order cancel / stock reservation expired)──► Cancelled (Stripe Session Expired)
   └──(payment_intent.payment_failed on open session)──► Stays Pending (records FailureCode/Count for card retry)
```

### Key Safeguards
- **Hosted Checkout Return Pages Never Fulfill:** `GET /api/payments/sessions/{sessionId}` is strictly read-only (`IsConfirmedByWebhook`). Orders transition to `Paid` **only** after a cryptographically verified Stripe webhook confirms `payment_status != "unpaid"` and exact minor-unit amount/currency match.
- **Dynamic Payment Methods:** `SessionCreateOptions` intentionally omits `PaymentMethodTypes`, enabling Stripe's dynamic payment methods configured in the Stripe Dashboard.
- **Metadata Propagation:** `order_id`, `order_number`, `payment_id`, and `customer_id` are written to both `Session.Metadata` and `Session.PaymentIntentData.Metadata` so `payment_intent.payment_failed` and `charge.refunded` events correlate reliably.
- **Reservation TTL vs. Stripe Minimum Expiration:** Stripe requires `expires_at` between 30 minutes and 24 hours. `StripePaymentGateway.ComputeValidExpiresAt` clamps expiration into Stripe's valid range, while `CancelOrderCommand` and `ReservationExpiredIntegrationEvent` actively expire open Stripe Checkout Sessions via `SessionService.ExpireAsync`. If a late payment still arrives after order closure or stock exhaustion, `PaymentEventHandlers` triggers an automatic Stripe refund.
- **Idempotency & Out-of-Order Delivery:** Every processed Stripe Event ID is persisted in `payments.ProcessedWebhookEvents` (`PK (Provider, ProviderEventId)`) atomically inside the state-transition transaction. Duplicate deliveries return `200 OK` (`Duplicate: true`). Late failure/expiration webhooks arriving after `Succeeded`/`Refunded` are safely ignored.

---

## 3. API Endpoints

| Method | Route | Auth | Purpose |
| --- | --- | --- | --- |
| `POST` | `/api/checkout/place-order` | Bearer JWT | Creates order, reserves stock, and (when `Payments:Provider=Stripe`) returns `CheckoutUrl`, `SessionId`, `ExpiresAtUtc`. |
| `POST` | `/api/payments/orders/{orderId}/checkout-session` | Bearer JWT | Creates or idempotently reuses an active Stripe Checkout Session for a pending order using server-side totals. |
| `GET` | `/api/payments/orders/{orderId}` | Bearer JWT | Returns latest payment state for an order (customer-isolated; Admins can view all). |
| `GET` | `/api/payments/sessions/{sessionId}` | Bearer JWT | Read-only status check for frontend success/cancel redirect pages. |
| `POST` | `/api/payments/webhooks/stripe` | `Stripe-Signature` HMAC | Authoritative Stripe webhook receiver (`256 KB` payload limit, raw body verification). |

---

## 4. Security & Local Development Setup

Never commit Stripe API keys (`rk_*`, `sk_*`) or webhook secrets (`whsec_*`). `SensitiveDataMasker` also scrubs Stripe keys and `Stripe-Signature` headers from logs and exceptions.

### Recommended Local Setup (ASP.NET Core User Secrets + Stripe Sandbox)
Use a **Restricted API Key (`rk_test_...`)** with least-privilege permissions (Checkout Sessions write, PaymentIntents read, Refunds write) from your Stripe Sandbox rather than a full secret key:

```powershell
# 1. Apply Payments SQL Server migration (Development only)
dotnet run --project NorthStarRebuilt -- --initialize-payments

# 2. Configure User Secrets (never committed to Git)
dotnet user-secrets --project NorthStarRebuilt set "Payments:Provider" "Stripe"
dotnet user-secrets --project NorthStarRebuilt set "Payments:Stripe:ApiKey" "rk_test_..."

# 3. Start Stripe CLI webhook listener and copy the printed whsec_... signing secret
stripe listen --forward-to http://localhost:5212/api/payments/webhooks/stripe --events checkout.session.completed,checkout.session.async_payment_succeeded,checkout.session.async_payment_failed,checkout.session.expired,payment_intent.payment_failed,charge.refunded

# 4. Store the CLI webhook signing secret in User Secrets
dotnet user-secrets --project NorthStarRebuilt set "Payments:Stripe:WebhookSecret" "whsec_..."

# 5. Start the API
dotnet run --project NorthStarRebuilt
```

In production, load `Payments__Stripe__ApiKey` and `Payments__Stripe__WebhookSecret` from a secrets vault (e.g., Azure Key Vault, AWS Secrets Manager, or GCP Secret Manager) and configure Stripe Dashboard webhook endpoint IP allowlisting and CSP headers (`https://*.stripe.com`).

---

## 5. Testing Tiers

1. **Tier 1 — Unit Tests (Fake/Mocked Gateway, No Network):**
   - `NorthStar.Domain.Payments.Tests` (20 tests): Aggregate invariants, valid/invalid transitions, out-of-order safety, 0/2/3-decimal minor-unit math.
   - `NorthStar.Application.Payments.Tests` (19 tests): Checkout initiation, idempotency, webhook orchestration, duplicate/concurrent collision handling, real `Stripe.EventUtility.ConstructEvent` signature verification.
2. **Tier 2 — Application Integration Tests (`WebApplicationFactory` + SQL Server LocalDB, Stubbed Outbound Stripe HTTP + Real `EventUtility` Verification):**
   - `NorthStar.Integration.Payments.Tests` (11 tests): Repeatable/reversible migrations, OpenAPI & auth contracts, fail-closed webhook security, full Checkout → Payments → Outbox → Orders → Inventory persistence & rollback/release flows.
3. **Tier 3 — Real Stripe Test Mode Verification (Live Stripe Sandbox API + Stripe CLI):**
   - Live API smoke test (`StripeTestModeSmokeTests`): Run with `$env:NORTHSTAR_STRIPE_TEST_API_KEY="rk_test_..."` via `dotnet test NorthStar.Integration.Payments.Tests --filter StripeTestModeSmokeTests`.
   - Live Stripe CLI webhook forwarding: Verified via `stripe listen --forward-to ...` + `stripe trigger checkout.session.completed` / `payment_intent.payment_failed` / `checkout.session.expired` against a running local `NorthStarRebuilt` host.

---

## 6. Egypt Business & Production Deployment Note

Stripe does **not** natively support opening a direct Stripe merchant account for businesses legally registered in Egypt (Egypt is currently supported only as a recipient country/currency for Stripe Global Payouts, not direct merchant acquiring).

- **Development & Testing:** Fully supported via Stripe Sandboxes (`Test Mode`) and Stripe CLI.
- **Production Launch Options:**
  1. Incorporate a foreign legal entity in a Stripe-supported country (e.g., US LLC via Stripe Atlas or UK Ltd with compliant banking) to activate live Stripe acquiring.
  2. Implement a locally licensed Egyptian payment provider (e.g., **Paymob**) as a second `IPaymentGateway` implementation inside `NorthStar.Infrastructure.Payments` without changing `Orders`, `Checkout`, `Inventory`, or `Payments` domain/application code.
