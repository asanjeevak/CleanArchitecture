using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CleanArchitecture.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class UseProviderNeutralInventory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_products_AvailableQuantity",
                table: "products");

            migrationBuilder.DropCheckConstraint(
                name: "CK_products_UnitPrice",
                table: "products");

            migrationBuilder.DropCheckConstraint(
                name: "CK_order_items_Quantity",
                table: "order_items");

            migrationBuilder.DropCheckConstraint(
                name: "CK_order_items_UnitPrice",
                table: "order_items");

            migrationBuilder.DropColumn(
                name: "RowVersion",
                table: "products");

            migrationBuilder.AddCheckConstraint(
                name: "CK_products_AvailableQuantity",
                table: "products",
                sql: "\"AvailableQuantity\" >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_products_UnitPrice",
                table: "products",
                sql: "\"UnitPrice\" > 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_order_items_Quantity",
                table: "order_items",
                sql: "\"Quantity\" > 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_order_items_UnitPrice",
                table: "order_items",
                sql: "\"UnitPrice\" > 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_products_AvailableQuantity",
                table: "products");

            migrationBuilder.DropCheckConstraint(
                name: "CK_products_UnitPrice",
                table: "products");

            migrationBuilder.DropCheckConstraint(
                name: "CK_order_items_Quantity",
                table: "order_items");

            migrationBuilder.DropCheckConstraint(
                name: "CK_order_items_UnitPrice",
                table: "order_items");

            migrationBuilder.AddColumn<byte[]>(
                name: "RowVersion",
                table: "products",
                type: "rowversion",
                rowVersion: true,
                nullable: false,
                defaultValue: new byte[0]);

            migrationBuilder.AddCheckConstraint(
                name: "CK_products_AvailableQuantity",
                table: "products",
                sql: "[AvailableQuantity] >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_products_UnitPrice",
                table: "products",
                sql: "[UnitPrice] > 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_order_items_Quantity",
                table: "order_items",
                sql: "[Quantity] > 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_order_items_UnitPrice",
                table: "order_items",
                sql: "[UnitPrice] > 0");
        }
    }
}
