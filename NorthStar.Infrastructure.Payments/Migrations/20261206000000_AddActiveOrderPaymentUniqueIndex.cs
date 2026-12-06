using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NorthStar.Infrastructure.Payments.Migrations
{
    /// <inheritdoc />
    public partial class AddActiveOrderPaymentUniqueIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "UX_Payments_OrderId_Active",
                schema: "payments",
                table: "Payments",
                column: "OrderId",
                unique: true,
                filter: "[Status] IN (1, 2)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_Payments_OrderId_Active",
                schema: "payments",
                table: "Payments");
        }
    }
}
