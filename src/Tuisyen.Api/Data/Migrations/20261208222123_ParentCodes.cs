using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Tuisyen.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class ParentCodes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "parent_codes",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    student_id = table.Column<int>(type: "integer", nullable: false),
                    selector = table.Column<string>(type: "character varying(5)", maxLength: 5, nullable: false),
                    verifier_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by_id = table.Column<int>(type: "integer", nullable: false),
                    used_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_parent_codes", x => x.id);
                    table.CheckConstraint("ck_parent_codes_expiry", "expires_at > created_at");
                    table.CheckConstraint("ck_parent_codes_hash", "octet_length(verifier_hash) = 32");
                    table.CheckConstraint("ck_parent_codes_selector", "selector ~ '^[0-9A-HJKMNP-TV-Z]{5}$'");
                    table.ForeignKey(
                        name: "fk_parent_codes_staff_users_created_by_id",
                        column: x => x.created_by_id,
                        principalTable: "staff_users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_parent_codes_students_student_id",
                        column: x => x.student_id,
                        principalTable: "students",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_parent_codes_created_by_id",
                table: "parent_codes",
                column: "created_by_id");

            migrationBuilder.CreateIndex(
                name: "ix_parent_codes_selector",
                table: "parent_codes",
                column: "selector",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_parent_codes_student_id",
                table: "parent_codes",
                column: "student_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "parent_codes");
        }
    }
}
