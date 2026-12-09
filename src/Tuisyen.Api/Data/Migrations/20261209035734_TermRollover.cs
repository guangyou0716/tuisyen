using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Tuisyen.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class TermRollover : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "rolled_from_id",
                table: "classes",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ux_classes_rolled_from",
                table: "classes",
                column: "rolled_from_id",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_classes_classes_rolled_from_id",
                table: "classes",
                column: "rolled_from_id",
                principalTable: "classes",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_classes_classes_rolled_from_id",
                table: "classes");

            migrationBuilder.DropIndex(
                name: "ux_classes_rolled_from",
                table: "classes");

            migrationBuilder.DropColumn(
                name: "rolled_from_id",
                table: "classes");
        }
    }
}
