using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NorthStar.Infrastructure.Orders.Migrations
{
    /// <inheritdoc />
    public partial class InitialOrders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "orders");

            migrationBuilder.CreateTable(
                name: "CheckoutIdempotencyRecords",
                schema: "orders",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CustomerId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false, collation: "Latin1_General_100_BIN2"),
                    IdempotencyKey = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false, collation: "Latin1_General_100_BIN2"),
                    RequestHash = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ResponsePayload = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2(7)", precision: 7, nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2(7)", precision: 7, nullable: true),
                    ExpiresAt = table.Column<DateTime>(type: "datetime2(7)", precision: 7, nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CheckoutIdempotencyRecords", x => x.Id);
                    table.CheckConstraint("CK_CheckoutIdempotencyRecords_Status", "[Status] IN (1, 2, 3)");
                });

            migrationBuilder.CreateTable(
                name: "Orders",
                schema: "orders",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrderNumber = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: false),
                    CustomerId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Status = table.Column<int>(type: "int", nullable: false),
                    PaymentStatus = table.Column<int>(type: "int", nullable: false),
                    Shipping_RecipientName = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                    Shipping_Line1 = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Shipping_Line2 = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Shipping_City = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Shipping_StateOrProvince = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    Shipping_PostalCode = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    Shipping_Country = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Shipping_Phone = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: true),
                    Billing_RecipientName = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: true),
                    Billing_Line1 = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Billing_Line2 = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Billing_City = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    Billing_StateOrProvince = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    Billing_PostalCode = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: true),
                    Billing_Country = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    Billing_Phone = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: true),
                    ShippingMethodCode = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    ShippingMethodName = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    CouponCode = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    Currency = table.Column<string>(type: "char(3)", unicode: false, fixedLength: true, maxLength: 3, nullable: false),
                    ReservationId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ReservationExpiresAt = table.Column<DateTime>(type: "datetime2(7)", precision: 7, nullable: true),
                    PaymentProvider = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    PaymentIntentId = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: true),
                    PaymentFailureReason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    CancellationReason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    RefundReason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    ShippingCarrier = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    ShippingTrackingNumber = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    PaidAt = table.Column<DateTime>(type: "datetime2(7)", precision: 7, nullable: true),
                    ProcessingStartedAt = table.Column<DateTime>(type: "datetime2(7)", precision: 7, nullable: true),
                    ShippedAt = table.Column<DateTime>(type: "datetime2(7)", precision: 7, nullable: true),
                    DeliveredAt = table.Column<DateTime>(type: "datetime2(7)", precision: 7, nullable: true),
                    CancelledAt = table.Column<DateTime>(type: "datetime2(7)", precision: 7, nullable: true),
                    RefundedAt = table.Column<DateTime>(type: "datetime2(7)", precision: 7, nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                    DiscountAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    ShippingCost = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Subtotal = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    TaxAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    TotalAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2(7)", precision: 7, nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2(7)", precision: 7, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Orders", x => x.Id);
                    table.CheckConstraint("CK_Orders_Amounts", "[Subtotal] >= 0 AND [DiscountAmount] >= 0 AND [DiscountAmount] <= [Subtotal] AND [ShippingCost] >= 0 AND [TaxAmount] >= 0 AND [TotalAmount] >= 0");
                    table.CheckConstraint("CK_Orders_Id", "[Id] <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("CK_Orders_PaymentStatus", "[PaymentStatus] IN (1, 2, 3, 4, 5, 6)");
                    table.CheckConstraint("CK_Orders_Status", "[Status] IN (1, 2, 3, 4, 5, 6, 7, 8)");
                });

            migrationBuilder.CreateTable(
                name: "OutboxMessages",
                schema: "orders",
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
                name: "ProcessedPaymentEvents",
                schema: "orders",
                columns: table => new
                {
                    Provider = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    ProviderEventId = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: false),
                    EventType = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ProcessedAt = table.Column<DateTime>(type: "datetime2(7)", precision: 7, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProcessedPaymentEvents", x => new { x.Provider, x.ProviderEventId });
                });

            migrationBuilder.CreateTable(
                name: "OrderItems",
                schema: "orders",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProductVariantId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ProductName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    ProductSku = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    VariantSku = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    VariantSize = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    VariantColor = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    ImageUrl = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    Currency = table.Column<string>(type: "char(3)", unicode: false, fixedLength: true, maxLength: 3, nullable: false),
                    Quantity = table.Column<int>(type: "int", nullable: false),
                    LineTotal = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    UnitPrice = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrderItems", x => x.Id);
                    table.CheckConstraint("CK_OrderItems_Amounts", "[UnitPrice] >= 0 AND [LineTotal] >= 0");
                    table.CheckConstraint("CK_OrderItems_ProductId", "[ProductId] <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("CK_OrderItems_Quantity", "[Quantity] > 0");
                    table.ForeignKey(
                        name: "FK_OrderItems_Orders_OrderId",
                        column: x => x.OrderId,
                        principalSchema: "orders",
                        principalTable: "Orders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CheckoutIdempotency_ExpiresAt",
                schema: "orders",
                table: "CheckoutIdempotencyRecords",
                column: "ExpiresAt");

            migrationBuilder.CreateIndex(
                name: "UX_CheckoutIdempotency_Customer_Key",
                schema: "orders",
                table: "CheckoutIdempotencyRecords",
                columns: new[] { "CustomerId", "IdempotencyKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OrderItems_OrderId",
                schema: "orders",
                table: "OrderItems",
                column: "OrderId");

            migrationBuilder.CreateIndex(
                name: "UX_OrderItems_Order_Product_NoVariant",
                schema: "orders",
                table: "OrderItems",
                columns: new[] { "OrderId", "ProductId" },
                unique: true,
                filter: "[ProductVariantId] IS NULL");

            migrationBuilder.CreateIndex(
                name: "UX_OrderItems_Order_Product_Variant",
                schema: "orders",
                table: "OrderItems",
                columns: new[] { "OrderId", "ProductId", "ProductVariantId" },
                unique: true,
                filter: "[ProductVariantId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Orders_CustomerId_CreatedAt",
                schema: "orders",
                table: "Orders",
                columns: new[] { "CustomerId", "CreatedAt" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "IX_Orders_PaymentIntentId",
                schema: "orders",
                table: "Orders",
                column: "PaymentIntentId",
                filter: "[PaymentIntentId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Orders_ReservationId",
                schema: "orders",
                table: "Orders",
                column: "ReservationId",
                filter: "[ReservationId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Orders_Status_CreatedAt",
                schema: "orders",
                table: "Orders",
                columns: new[] { "Status", "CreatedAt" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "UX_Orders_OrderNumber",
                schema: "orders",
                table: "Orders",
                column: "OrderNumber",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OutboxMessages_Unprocessed",
                schema: "orders",
                table: "OutboxMessages",
                column: "OccurredAt",
                filter: "[ProcessedAt] IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CheckoutIdempotencyRecords",
                schema: "orders");

            migrationBuilder.DropTable(
                name: "OrderItems",
                schema: "orders");

            migrationBuilder.DropTable(
                name: "OutboxMessages",
                schema: "orders");

            migrationBuilder.DropTable(
                name: "ProcessedPaymentEvents",
                schema: "orders");

            migrationBuilder.DropTable(
                name: "Orders",
                schema: "orders");
        }
    }
}
