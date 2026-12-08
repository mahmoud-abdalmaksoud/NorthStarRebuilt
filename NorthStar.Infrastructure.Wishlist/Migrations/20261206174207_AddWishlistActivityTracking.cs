using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NorthStar.Infrastructure.Wishlist.Migrations
{
    /// <inheritdoc />
    public partial class AddWishlistActivityTracking : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "WishlistActivityEvents",
                schema: "wishlist",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EventType = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: false),
                    OccurredAtUtc = table.Column<DateTime>(type: "datetime2(7)", precision: 7, nullable: false),
                    LocalBusinessDate = table.Column<DateOnly>(type: "date", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WishlistActivityEvents", x => x.Id);
                    table.CheckConstraint("CK_WishlistActivityEvents_EventType", "[EventType] IN ('Added', 'Removed')");
                });

            migrationBuilder.CreateTable(
                name: "WishlistCoverageMetadata",
                schema: "wishlist",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    ActivityTrackingStartedAtUtc = table.Column<DateTime>(type: "datetime2(7)", precision: 7, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WishlistCoverageMetadata", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_WishlistActivityEvents_Occurred_Product",
                schema: "wishlist",
                table: "WishlistActivityEvents",
                columns: new[] { "OccurredAtUtc", "ProductId" });

            migrationBuilder.CreateIndex(
                name: "IX_WishlistActivityEvents_Product_Type_Occurred",
                schema: "wishlist",
                table: "WishlistActivityEvents",
                columns: new[] { "ProductId", "EventType", "OccurredAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "WishlistActivityEvents",
                schema: "wishlist");

            migrationBuilder.DropTable(
                name: "WishlistCoverageMetadata",
                schema: "wishlist");
        }
    }
}
