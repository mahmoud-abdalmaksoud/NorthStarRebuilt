# Inventory Module

Inventory is the authoritative source of truth for warehouse locations, stock balances, stock movements, and order stock reservations in NorthStarRebuilt.

## Architecture

| Project | Responsibility |
| --- | --- |
| `NorthStar.Domain.Inventory` | Sealed aggregates (`Warehouse`, `InventoryItem`, `StockReservation`), child `StockReservationItem`, immutable `StockMovement` ledger, `StockTransfer` domain service, strongly typed IDs, value objects, and domain events |
| `NorthStar.Application.Inventory` | MediatR commands/queries, FluentValidation, `InventoryCommandExecutor` (atomic transactions + optimistic concurrency retry), public contracts (`IInventoryAvailabilityService`, `IInventoryReservationService`, integration events) |
| `NorthStar.Persistence.Inventory` | `InventoryDbContext` (`inventory` schema), EF Core configurations, SQL `CHECK` constraints, filtered unique indexes, persisted computed `AvailableQuantity`, `StockMovement` immutability guard, transactional Outbox, repositories |
| `NorthStar.Infrastructure.Inventory` | EF Core migrations (`dbo.__InventoryMigrationsHistory`), design-time context factory, and persistence/background registration |
| `NorthStar.Api.Inventory` | RESTful MVC controllers for inventory, stock operations, reservations, and warehouses using shared RFC 7807 Problem Details |

## Routes

### Public Storefront Availability
| Method | Route | Auth |
| --- | --- | --- |
| `GET` | `/api/inventory/{productId}/availability` | Anonymous |

### Admin Stock & Audit Operations (`AdminOnly`)
| Method | Route | Description |
| --- | --- | --- |
| `GET` | `/api/inventory` | Paginated, filterable, sortable stock balances |
| `GET` | `/api/inventory/{productId}` | Per-warehouse stock breakdown for a product |
| `GET` | `/api/inventory/movements` | Paginated stock movement audit history |
| `GET` | `/api/inventory/{productId}/movements` | Product-scoped stock movement audit history |
| `GET` | `/api/inventory/low-stock` | Paginated low-stock items |
| `GET` | `/api/inventory/out-of-stock` | Paginated out-of-stock items |
| `POST` | `/api/inventory/receive` | Receive stock (`StockIn`) |
| `POST` | `/api/inventory/increase` | Increase stock (`StockIn` / `Return`) |
| `POST` | `/api/inventory/decrease` | Decrease stock (`StockOut` / `DamagedStock`) |
| `POST` | `/api/inventory/adjust` | Signed stock adjustment (`Adjustment`) |
| `PUT` | `/api/inventory/threshold` | Configure per-item low-stock threshold |
| `POST` | `/api/inventory/transfer` | Atomic inter-warehouse stock transfer |

### Admin Reservations (`AdminOnly`)
| Method | Route | Description |
| --- | --- | --- |
| `POST` | `/api/inventory/reservations` | Create multi-line atomic order reservation |
| `GET` | `/api/inventory/reservations/active` | Paginated active reservations |
| `GET` | `/api/inventory/reservations/{reservationId}` | Get reservation by ID |
| `GET` | `/api/inventory/reservations/by-order/{orderId}` | Get reservations by order ID |
| `POST` | `/api/inventory/reservations/{reservationId}/release` | Release / cancel reservation |
| `POST` | `/api/inventory/reservations/{reservationId}/fulfill` | Fulfill reservation |

### Admin Warehouses (`AdminOnly`)
| Method | Route | Description |
| --- | --- | --- |
| `POST` | `/api/warehouses` | Create warehouse |
| `GET` | `/api/warehouses` | Paginated warehouse list |
| `GET` | `/api/warehouses/{warehouseId}` | Get warehouse by ID |
| `PUT` | `/api/warehouses/{warehouseId}` | Update warehouse details |
| `PUT` | `/api/warehouses/{warehouseId}/status` | Activate / deactivate warehouse |
| `GET` | `/api/warehouses/{warehouseId}/inventory` | Paginated warehouse inventory |

## Database Setup

Inventory uses `ConnectionStrings:Catalog` with the `inventory` schema and `dbo.__InventoryMigrationsHistory`. Apply in Development from the solution root:

```powershell
dotnet run --project NorthStarRebuilt --launch-profile http -- --initialize-inventory
```

## Verification

```powershell
$env:NORTHSTAR_TEST_SQLSERVER = "Server=(localdb)\TestDB;Database=master;Integrated Security=True;TrustServerCertificate=True"
dotnet test NorthStar.Domain.Inventory.Tests --configuration Release
dotnet test NorthStar.Application.Inventory.Tests --configuration Release
dotnet test NorthStar.Integration.Inventory.Tests --configuration Release
```
