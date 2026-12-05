using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NorthStar.Infrastructure.Payments.Migrations
{
    /// <inheritdoc />
    public partial class InitialPayments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "payments");

            migrationBuilder.CreateTable(
                name: "OutboxMessages",
                schema: "payments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EventType = table.Column<string>(type: "varchar(200)", unicode: false, maxLength: 200, nullable: false),
                    Payload = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    OccurredAt = table.Column<DateTime>(type: "datetime2(7)", precision: 7, nullable: false),
                    ProcessedAt = table.Column<DateTime>(type: "datetime2(7)", precision: 7, nullable: true),
                    RetryCount = table.Column<int>(type: "int", nullable: false),
                    LastError = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OutboxMessages", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Payments",
                schema: "payments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrderNumber = table.Column<string>(type: "varchar(40)", unicode: false, maxLength: 40, nullable: false),
                    CustomerId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Provider = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    Currency = table.Column<string>(type: "char(3)", unicode: false, fixedLength: true, maxLength: 3, nullable: false),
                    ExternalSessionId = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: true),
                    ExternalPaymentIntentId = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: true),
                    ExternalRefundId = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: true),
                    CheckoutUrl = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: true),
                    FailureCode = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: true),
                    FailureReason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    FailureCount = table.Column<int>(type: "int", nullable: false),
                    ExpiresAt = table.Column<DateTime>(type: "datetime2(7)", precision: 7, nullable: true),
                    CompletedAt = table.Column<DateTime>(type: "datetime2(7)", precision: 7, nullable: true),
                    FailedAt = table.Column<DateTime>(type: "datetime2(7)", precision: 7, nullable: true),
                    ExpiredAt = table.Column<DateTime>(type: "datetime2(7)", precision: 7, nullable: true),
                    CancelledAt = table.Column<DateTime>(type: "datetime2(7)", precision: 7, nullable: true),
                    RefundedAt = table.Column<DateTime>(type: "datetime2(7)", precision: 7, nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2(7)", precision: 7, nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2(7)", precision: 7, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Payments", x => x.Id);
                    table.CheckConstraint("CK_Payments_Amount", "[Amount] > 0");
                    table.CheckConstraint("CK_Payments_FailureCount", "[FailureCount] >= 0");
                    table.CheckConstraint("CK_Payments_Id", "[Id] <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("CK_Payments_OrderId", "[OrderId] <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("CK_Payments_Status", "[Status] IN (1, 2, 3, 4, 5, 6, 7)");
                });

            migrationBuilder.CreateTable(
                name: "ProcessedWebhookEvents",
                schema: "payments",
                columns: table => new
                {
                    Provider = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    ProviderEventId = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: false),
                    EventType = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: false),
                    PaymentId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Outcome = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: false),
                    ProcessedAt = table.Column<DateTime>(type: "datetime2(7)", precision: 7, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProcessedWebhookEvents", x => new { x.Provider, x.ProviderEventId });
                });

            migrationBuilder.CreateIndex(
                name: "IX_PaymentsOutboxMessages_Pending",
                schema: "payments",
                table: "OutboxMessages",
                columns: new[] { "ProcessedAt", "OccurredAt" },
                filter: "[ProcessedAt] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Payments_CustomerId_CreatedAt",
                schema: "payments",
                table: "Payments",
                columns: new[] { "CustomerId", "CreatedAt" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "IX_Payments_ExternalPaymentIntentId",
                schema: "payments",
                table: "Payments",
                column: "ExternalPaymentIntentId",
                filter: "[ExternalPaymentIntentId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Payments_OrderId_CreatedAt",
                schema: "payments",
                table: "Payments",
                columns: new[] { "OrderId", "CreatedAt" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "UX_Payments_ExternalSessionId",
                schema: "payments",
                table: "Payments",
                column: "ExternalSessionId",
                unique: true,
                filter: "[ExternalSessionId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ProcessedWebhookEvents_ProcessedAt",
                schema: "payments",
                table: "ProcessedWebhookEvents",
                column: "ProcessedAt");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "OutboxMessages",
                schema: "payments");

            migrationBuilder.DropTable(
                name: "Payments",
                schema: "payments");

            migrationBuilder.DropTable(
                name: "ProcessedWebhookEvents",
                schema: "payments");
        }
    }
}
