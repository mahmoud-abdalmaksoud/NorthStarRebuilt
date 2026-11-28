using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NorthStar.Infrastructure.Inventory.Migrations
{
    /// <inheritdoc />
    public partial class InitialInventory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "inventory");

            migrationBuilder.CreateTable(
                name: "OutboxMessages",
                schema: "inventory",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EventType = table.Column<string>(type: "varchar(200)", unicode: false, maxLength: 200, nullable: false),
                    Payload = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    OccurredAt = table.Column<DateTime>(type: "datetime2(7)", precision: 7, nullable: false),
                    ProcessedAt = table.Column<DateTime>(type: "datetime2(7)", precision: 7, nullable: true),
                    RetryCount = table.Column<int>(type: "int", nullable: false),
                    Error = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OutboxMessages", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "StockReservations",
                schema: "inventory",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    CreatedBy = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false, collation: "Latin1_General_100_BIN2"),
                    ExpiresAt = table.Column<DateTime>(type: "datetime2(7)", precision: 7, nullable: false),
                    ReleasedAt = table.Column<DateTime>(type: "datetime2(7)", precision: 7, nullable: true),
                    FulfilledAt = table.Column<DateTime>(type: "datetime2(7)", precision: 7, nullable: true),
                    ExpiredAt = table.Column<DateTime>(type: "datetime2(7)", precision: 7, nullable: true),
                    ReleaseReason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2(7)", precision: 7, nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2(7)", precision: 7, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StockReservations", x => x.Id);
                    table.CheckConstraint("CK_StockReservations_ExpiresAt", "[ExpiresAt] > [CreatedAt]");
                    table.CheckConstraint("CK_StockReservations_OrderId", "[OrderId] <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("CK_StockReservations_Status", "[Status] IN (1, 2, 3, 4)");
                });

            migrationBuilder.CreateTable(
                name: "Warehouses",
                schema: "inventory",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Code = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: false),
                    Name = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    AddressLine = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    City = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    StateOrProvince = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    PostalCode = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: true),
                    Country = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2(7)", precision: 7, nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2(7)", precision: 7, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Warehouses", x => x.Id);
                    table.CheckConstraint("CK_Warehouses_Id", "[Id] <> '00000000-0000-0000-0000-000000000000'");
                });

            migrationBuilder.CreateTable(
                name: "InventoryItems",
                schema: "inventory",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProductVariantId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    WarehouseId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OnHandQuantity = table.Column<int>(type: "int", nullable: false),
                    ReservedQuantity = table.Column<int>(type: "int", nullable: false),
                    LowStockThreshold = table.Column<int>(type: "int", nullable: true),
                    AvailableQuantity = table.Column<int>(type: "int", nullable: false, computedColumnSql: "[OnHandQuantity] - [ReservedQuantity]", stored: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2(7)", precision: 7, nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2(7)", precision: 7, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InventoryItems", x => x.Id);
                    table.CheckConstraint("CK_InventoryItems_AvailableQuantity", "[OnHandQuantity] >= [ReservedQuantity]");
                    table.CheckConstraint("CK_InventoryItems_LowStockThreshold", "[LowStockThreshold] IS NULL OR [LowStockThreshold] >= 0");
                    table.CheckConstraint("CK_InventoryItems_OnHandQuantity", "[OnHandQuantity] >= 0");
                    table.CheckConstraint("CK_InventoryItems_ProductId", "[ProductId] <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("CK_InventoryItems_ProductVariantId", "[ProductVariantId] IS NULL OR [ProductVariantId] <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("CK_InventoryItems_ReservedQuantity", "[ReservedQuantity] >= 0");
                    table.ForeignKey(
                        name: "FK_InventoryItems_Warehouses_WarehouseId",
                        column: x => x.WarehouseId,
                        principalSchema: "inventory",
                        principalTable: "Warehouses",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "StockMovements",
                schema: "inventory",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    InventoryItemId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProductVariantId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    WarehouseId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MovementType = table.Column<int>(type: "int", nullable: false),
                    Quantity = table.Column<int>(type: "int", nullable: false),
                    OnHandDelta = table.Column<int>(type: "int", nullable: false),
                    ReservedDelta = table.Column<int>(type: "int", nullable: false),
                    OnHandAfter = table.Column<int>(type: "int", nullable: false),
                    ReservedAfter = table.Column<int>(type: "int", nullable: false),
                    ReferenceId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ReferenceType = table.Column<int>(type: "int", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    OccurredAt = table.Column<DateTime>(type: "datetime2(7)", precision: 7, nullable: false),
                    ActorId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false, collation: "Latin1_General_100_BIN2")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StockMovements", x => x.Id);
                    table.CheckConstraint("CK_StockMovements_AvailableAfter", "[OnHandAfter] >= [ReservedAfter]");
                    table.CheckConstraint("CK_StockMovements_OnHandAfter", "[OnHandAfter] >= 0");
                    table.CheckConstraint("CK_StockMovements_ProductId", "[ProductId] <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("CK_StockMovements_ProductVariantId", "[ProductVariantId] IS NULL OR [ProductVariantId] <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("CK_StockMovements_Quantity", "[Quantity] > 0");
                    table.CheckConstraint("CK_StockMovements_ReferenceId", "[ReferenceId] IS NULL OR [ReferenceId] <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("CK_StockMovements_ReservedAfter", "[ReservedAfter] >= 0");
                    table.ForeignKey(
                        name: "FK_StockMovements_InventoryItems_InventoryItemId",
                        column: x => x.InventoryItemId,
                        principalSchema: "inventory",
                        principalTable: "InventoryItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_StockMovements_Warehouses_WarehouseId",
                        column: x => x.WarehouseId,
                        principalSchema: "inventory",
                        principalTable: "Warehouses",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "StockReservationItems",
                schema: "inventory",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ReservationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    InventoryItemId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProductVariantId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    WarehouseId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Quantity = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StockReservationItems", x => x.Id);
                    table.CheckConstraint("CK_StockReservationItems_ProductId", "[ProductId] <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("CK_StockReservationItems_ProductVariantId", "[ProductVariantId] IS NULL OR [ProductVariantId] <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("CK_StockReservationItems_Quantity", "[Quantity] > 0");
                    table.ForeignKey(
                        name: "FK_StockReservationItems_InventoryItems_InventoryItemId",
                        column: x => x.InventoryItemId,
                        principalSchema: "inventory",
                        principalTable: "InventoryItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_StockReservationItems_StockReservations_ReservationId",
                        column: x => x.ReservationId,
                        principalSchema: "inventory",
                        principalTable: "StockReservations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_StockReservationItems_Warehouses_WarehouseId",
                        column: x => x.WarehouseId,
                        principalSchema: "inventory",
                        principalTable: "Warehouses",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryItems_Product_Variant",
                schema: "inventory",
                table: "InventoryItems",
                columns: new[] { "ProductId", "ProductVariantId" });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryItems_WarehouseId_Available",
                schema: "inventory",
                table: "InventoryItems",
                columns: new[] { "WarehouseId", "AvailableQuantity" });

            migrationBuilder.CreateIndex(
                name: "UX_InventoryItems_Standalone",
                schema: "inventory",
                table: "InventoryItems",
                columns: new[] { "ProductId", "WarehouseId" },
                unique: true,
                filter: "[ProductVariantId] IS NULL");

            migrationBuilder.CreateIndex(
                name: "UX_InventoryItems_Variant",
                schema: "inventory",
                table: "InventoryItems",
                columns: new[] { "ProductId", "ProductVariantId", "WarehouseId" },
                unique: true,
                filter: "[ProductVariantId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_OutboxMessages_Unprocessed",
                schema: "inventory",
                table: "OutboxMessages",
                column: "OccurredAt",
                filter: "[ProcessedAt] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_StockMovements_InventoryItemId_OccurredAt",
                schema: "inventory",
                table: "StockMovements",
                columns: new[] { "InventoryItemId", "OccurredAt" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "IX_StockMovements_ProductId_OccurredAt",
                schema: "inventory",
                table: "StockMovements",
                columns: new[] { "ProductId", "OccurredAt" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "IX_StockMovements_ReferenceId",
                schema: "inventory",
                table: "StockMovements",
                column: "ReferenceId",
                filter: "[ReferenceId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_StockMovements_WarehouseId_OccurredAt",
                schema: "inventory",
                table: "StockMovements",
                columns: new[] { "WarehouseId", "OccurredAt" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "IX_StockReservationItems_InventoryItemId",
                schema: "inventory",
                table: "StockReservationItems",
                column: "InventoryItemId");

            migrationBuilder.CreateIndex(
                name: "IX_StockReservationItems_WarehouseId",
                schema: "inventory",
                table: "StockReservationItems",
                column: "WarehouseId");

            migrationBuilder.CreateIndex(
                name: "UX_StockReservationItems_Reservation_InventoryItem",
                schema: "inventory",
                table: "StockReservationItems",
                columns: new[] { "ReservationId", "InventoryItemId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_StockReservations_Active_ExpiresAt",
                schema: "inventory",
                table: "StockReservations",
                column: "ExpiresAt",
                filter: "[Status] = 1");

            migrationBuilder.CreateIndex(
                name: "IX_StockReservations_OrderId",
                schema: "inventory",
                table: "StockReservations",
                column: "OrderId");

            migrationBuilder.CreateIndex(
                name: "UX_StockReservations_OrderId_ActiveOrFulfilled",
                schema: "inventory",
                table: "StockReservations",
                column: "OrderId",
                unique: true,
                filter: "[Status] IN (1, 3)");

            migrationBuilder.CreateIndex(
                name: "IX_Warehouses_IsActive",
                schema: "inventory",
                table: "Warehouses",
                column: "IsActive");

            migrationBuilder.CreateIndex(
                name: "UX_Warehouses_Code",
                schema: "inventory",
                table: "Warehouses",
                column: "Code",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "OutboxMessages",
                schema: "inventory");

            migrationBuilder.DropTable(
                name: "StockMovements",
                schema: "inventory");

            migrationBuilder.DropTable(
                name: "StockReservationItems",
                schema: "inventory");

            migrationBuilder.DropTable(
                name: "InventoryItems",
                schema: "inventory");

            migrationBuilder.DropTable(
                name: "StockReservations",
                schema: "inventory");

            migrationBuilder.DropTable(
                name: "Warehouses",
                schema: "inventory");
        }
    }
}
