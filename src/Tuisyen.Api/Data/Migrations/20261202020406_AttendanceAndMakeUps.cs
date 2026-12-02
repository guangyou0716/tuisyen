using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Tuisyen.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AttendanceAndMakeUps : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "attendance",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    class_id = table.Column<int>(type: "integer", nullable: false),
                    student_id = table.Column<int>(type: "integer", nullable: false),
                    session_date = table.Column<DateOnly>(type: "date", nullable: false),
                    mark = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    is_make_up = table.Column<bool>(type: "boolean", nullable: false),
                    marked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_attendance", x => x.id);
                    table.CheckConstraint("ck_attendance_mark", "mark IN ('Present', 'Absent', 'Late')");
                    table.ForeignKey(
                        name: "fk_attendance_classes_class_id",
                        column: x => x.class_id,
                        principalTable: "classes",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_attendance_students_student_id",
                        column: x => x.student_id,
                        principalTable: "students",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "makeup_credits",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    student_id = table.Column<int>(type: "integer", nullable: false),
                    attendance_id = table.Column<int>(type: "integer", nullable: false),
                    from_class_id = table.Column<int>(type: "integer", nullable: false),
                    absent_on = table.Column<DateOnly>(type: "date", nullable: false),
                    expires_on = table.Column<DateOnly>(type: "date", nullable: false),
                    status = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    booked_class_id = table.Column<int>(type: "integer", nullable: true),
                    booked_on = table.Column<DateOnly>(type: "date", nullable: true),
                    booked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_makeup_credits", x => x.id);
                    table.CheckConstraint("ck_makeup_credits_booked", "(status = 'Booked') = (booked_class_id IS NOT NULL)");
                    table.CheckConstraint("ck_makeup_credits_booked_after_absence", "booked_on IS NULL OR booked_on >= absent_on");
                    table.CheckConstraint("ck_makeup_credits_booking_parts", "(booked_class_id IS NULL) = (booked_on IS NULL) AND (booked_on IS NULL) = (booked_at IS NULL)");
                    table.CheckConstraint("ck_makeup_credits_expiry", "expires_on >= absent_on");
                    table.CheckConstraint("ck_makeup_credits_status", "status IN ('Open', 'Booked', 'Void')");
                    table.ForeignKey(
                        name: "fk_makeup_credits_attendance_attendance_id",
                        column: x => x.attendance_id,
                        principalTable: "attendance",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_makeup_credits_classes_booked_class_id",
                        column: x => x.booked_class_id,
                        principalTable: "classes",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_makeup_credits_classes_from_class_id",
                        column: x => x.from_class_id,
                        principalTable: "classes",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_makeup_credits_students_student_id",
                        column: x => x.student_id,
                        principalTable: "students",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_attendance_student_id",
                table: "attendance",
                column: "student_id");

            migrationBuilder.CreateIndex(
                name: "ux_attendance_one_mark",
                table: "attendance",
                columns: new[] { "class_id", "session_date", "student_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_makeup_credits_attendance_id",
                table: "makeup_credits",
                column: "attendance_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_makeup_credits_booked_class_id_booked_on",
                table: "makeup_credits",
                columns: new[] { "booked_class_id", "booked_on" },
                filter: "status = 'Booked'");

            migrationBuilder.CreateIndex(
                name: "ix_makeup_credits_from_class_id",
                table: "makeup_credits",
                column: "from_class_id");

            migrationBuilder.CreateIndex(
                name: "ix_makeup_credits_student_id_status",
                table: "makeup_credits",
                columns: new[] { "student_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ux_makeup_credits_one_booking_per_session",
                table: "makeup_credits",
                columns: new[] { "student_id", "booked_class_id", "booked_on" },
                unique: true,
                filter: "status = 'Booked'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "makeup_credits");

            migrationBuilder.DropTable(
                name: "attendance");
        }
    }
}
