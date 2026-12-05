using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RestaurantFoodManagerSystem.Migrations
{
    /// <inheritdoc />
    public partial class AddKitchenSubmissionTracking : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SubmissionKind",
                table: "kitchen_orders",
                type: "nvarchar(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SubmittedByType",
                table: "kitchen_orders",
                type: "nvarchar(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SubmittedByUserId",
                table: "kitchen_orders",
                type: "int",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_kitchen_orders_SubmittedByUserId",
                table: "kitchen_orders",
                column: "SubmittedByUserId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_kitchen_orders_SubmissionKind",
                table: "kitchen_orders",
                sql: "[SubmissionKind] IS NULL OR [SubmissionKind] IN ('OrderSubmission','QuantityIncrease')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_kitchen_orders_SubmittedByType",
                table: "kitchen_orders",
                sql: "[SubmittedByType] IS NULL OR [SubmittedByType] IN ('Customer','Staff')");

            migrationBuilder.AddForeignKey(
                name: "FK_kitchen_orders_users_SubmittedByUserId",
                table: "kitchen_orders",
                column: "SubmittedByUserId",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_kitchen_orders_users_SubmittedByUserId",
                table: "kitchen_orders");

            migrationBuilder.DropIndex(
                name: "IX_kitchen_orders_SubmittedByUserId",
                table: "kitchen_orders");

            migrationBuilder.DropCheckConstraint(
                name: "CK_kitchen_orders_SubmissionKind",
                table: "kitchen_orders");

            migrationBuilder.DropCheckConstraint(
                name: "CK_kitchen_orders_SubmittedByType",
                table: "kitchen_orders");

            migrationBuilder.DropColumn(
                name: "SubmissionKind",
                table: "kitchen_orders");

            migrationBuilder.DropColumn(
                name: "SubmittedByType",
                table: "kitchen_orders");

            migrationBuilder.DropColumn(
                name: "SubmittedByUserId",
                table: "kitchen_orders");
        }
    }
}
