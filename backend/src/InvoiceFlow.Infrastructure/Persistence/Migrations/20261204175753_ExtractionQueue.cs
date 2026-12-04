using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace InvoiceFlow.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ExtractionQueue : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "actor_id",
                table: "audit_events",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.CreateTable(
                name: "extraction_jobs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    invoice_id = table.Column<Guid>(type: "uuid", nullable: false),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    attempt_count = table.Column<int>(type: "integer", nullable: false),
                    attempt_token = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "clock_timestamp()"),
                    available_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "clock_timestamp()"),
                    lease_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    failure_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_extraction_jobs", x => x.id);
                    table.CheckConstraint("ck_extraction_job_state", "attempt_count BETWEEN 0 AND 3 AND (\n    (state = 'Running' AND attempt_count >= 1 AND attempt_token IS NOT NULL AND lease_until IS NOT NULL AND finished_at IS NULL)\n    OR (state = 'Queued' AND attempt_count < 3 AND attempt_token IS NULL AND lease_until IS NULL AND finished_at IS NULL)\n    OR (state IN ('Succeeded', 'Failed') AND attempt_count >= 1 AND attempt_token IS NOT NULL\n        AND lease_until IS NULL AND finished_at IS NOT NULL))");
                    table.ForeignKey(
                        name: "FK_extraction_jobs_invoices_invoice_id",
                        column: x => x.invoice_id,
                        principalTable: "invoices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "extraction_results",
                columns: table => new
                {
                    job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    attempt_token = table.Column<Guid>(type: "uuid", nullable: false),
                    suggestion = table.Column<string>(type: "jsonb", nullable: false),
                    model = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    schema_version = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    prompt_version = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    duration_ms = table.Column<long>(type: "bigint", nullable: false),
                    input_tokens = table.Column<int>(type: "integer", nullable: true),
                    output_tokens = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_extraction_results", x => x.job_id);
                    table.ForeignKey(
                        name: "FK_extraction_results_extraction_jobs_job_id",
                        column: x => x.job_id,
                        principalTable: "extraction_jobs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_extraction_jobs_available_at",
                table: "extraction_jobs",
                column: "available_at",
                filter: "state = 'Queued'");

            migrationBuilder.CreateIndex(
                name: "IX_extraction_jobs_invoice_id_created_at_id",
                table: "extraction_jobs",
                columns: new[] { "invoice_id", "created_at", "id" });

            migrationBuilder.CreateIndex(
                name: "IX_extraction_jobs_lease_until",
                table: "extraction_jobs",
                column: "lease_until",
                filter: "state = 'Running'");

            migrationBuilder.CreateIndex(
                name: "ux_extraction_active_invoice",
                table: "extraction_jobs",
                column: "invoice_id",
                unique: true,
                filter: "state IN ('Queued', 'Running')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "extraction_results");

            migrationBuilder.DropTable(
                name: "extraction_jobs");

            migrationBuilder.AlterColumn<Guid>(
                name: "actor_id",
                table: "audit_events",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}
