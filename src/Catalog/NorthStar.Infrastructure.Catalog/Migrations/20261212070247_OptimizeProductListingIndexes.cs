using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NorthStar.Infrastructure.Catalog.Migrations
{
    /// <inheritdoc />
    public partial class OptimizeProductListingIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_ProductVariants_ProductId_InStock",
                table: "ProductVariants",
                column: "ProductId",
                filter: "[IsActive] = 1 AND [StockQuantity] > 0");

            migrationBuilder.CreateIndex(
                name: "IX_Products_IsFeatured_CreatedAt_Id_Active",
                table: "Products",
                columns: new[] { "IsFeatured", "CreatedAt", "Id" },
                descending: new[] { false, true, false },
                filter: "[IsDeleted] = 0 AND [IsActive] = 1");

            migrationBuilder.CreateIndex(
                name: "IX_ProductImages_ProductId_IsMain_SortOrder_Id",
                table: "ProductImages",
                columns: new[] { "ProductId", "IsMain", "SortOrder", "Id" },
                descending: new[] { false, true, false, false })
                .Annotation("SqlServer:Include", new[] { "ImageUrl" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ProductVariants_ProductId_InStock",
                table: "ProductVariants");

            migrationBuilder.DropIndex(
                name: "IX_Products_IsFeatured_CreatedAt_Id_Active",
                table: "Products");

            migrationBuilder.DropIndex(
                name: "IX_ProductImages_ProductId_IsMain_SortOrder_Id",
                table: "ProductImages");
        }
    }
}
