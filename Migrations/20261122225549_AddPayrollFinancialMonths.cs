using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PersonalFinance.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddPayrollFinancialMonths : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "AfterPayrollOnSameDay",
                table: "ImportRows",
                type: "tinyint(1)",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "PayrollPeriodMonth",
                table: "ImportRows",
                type: "date",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "PayrollBoundaries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    UserId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    PeriodId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    PayrollEntryId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    ReceivedOn = table.Column<DateOnly>(type: "date", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PayrollBoundaries", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PayrollBoundaries_LedgerEntries_PayrollEntryId",
                        column: x => x.PayrollEntryId,
                        principalTable: "LedgerEntries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PayrollBoundaries_MonthlyPeriods_PeriodId",
                        column: x => x.PeriodId,
                        principalTable: "MonthlyPeriods",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_PayrollBoundaries_PayrollEntryId",
                table: "PayrollBoundaries",
                column: "PayrollEntryId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PayrollBoundaries_PeriodId",
                table: "PayrollBoundaries",
                column: "PeriodId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PayrollBoundaries_UserId_ReceivedOn",
                table: "PayrollBoundaries",
                columns: new[] { "UserId", "ReceivedOn" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PayrollBoundaries");

            migrationBuilder.DropColumn(
                name: "AfterPayrollOnSameDay",
                table: "ImportRows");

            migrationBuilder.DropColumn(
                name: "PayrollPeriodMonth",
                table: "ImportRows");
        }
    }
}
