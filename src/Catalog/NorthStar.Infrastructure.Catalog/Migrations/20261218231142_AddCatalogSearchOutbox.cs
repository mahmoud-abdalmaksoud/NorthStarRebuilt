using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NorthStar.Infrastructure.Catalog.Migrations
{
    /// <inheritdoc />
    public partial class AddCatalogSearchOutbox : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CatalogSearchOutboxMessages",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EventType = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    Reason = table.Column<string>(type: "varchar(100)", unicode: false, maxLength: 100, nullable: false),
                    ExpectedVersion = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    OccurredAt = table.Column<DateTime>(type: "datetime2(7)", precision: 7, nullable: false),
                    NextAttemptAt = table.Column<DateTime>(type: "datetime2(7)", precision: 7, nullable: false),
                    ProcessedAt = table.Column<DateTime>(type: "datetime2(7)", precision: 7, nullable: true),
                    RetryCount = table.Column<int>(type: "int", nullable: false),
                    MaxRetries = table.Column<int>(type: "int", nullable: false),
                    LastError = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CatalogSearchOutboxMessages", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CatalogSearchOutboxMessages_Pending",
                table: "CatalogSearchOutboxMessages",
                columns: new[] { "NextAttemptAt", "OccurredAt" },
                filter: "[ProcessedAt] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_CatalogSearchOutboxMessages_ProductId",
                table: "CatalogSearchOutboxMessages",
                columns: new[] { "ProductId", "ProcessedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CatalogSearchOutboxMessages");
        }
    }
}
