using InvoiceFlow.Application.Extraction;
using InvoiceFlow.Domain.Invoicing;
using Microsoft.EntityFrameworkCore;

namespace InvoiceFlow.Infrastructure.Persistence;

internal static class ExtractionModel
{
    internal static void Configure(ModelBuilder builder)
    {
        builder.Entity<ExtractionJob>(entity =>
        {
            entity.ToTable("extraction_jobs", table => table.HasCheckConstraint("ck_extraction_job_state",
                """
                attempt_count BETWEEN 0 AND 3 AND (
                    (state = 'Running' AND attempt_count >= 1 AND attempt_token IS NOT NULL AND lease_until IS NOT NULL AND finished_at IS NULL)
                    OR (state = 'Queued' AND attempt_count < 3 AND attempt_token IS NULL AND lease_until IS NULL AND finished_at IS NULL)
                    OR (state IN ('Succeeded', 'Failed') AND attempt_count >= 1 AND attempt_token IS NOT NULL
                        AND lease_until IS NULL AND finished_at IS NOT NULL))
                """));
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id");
            entity.Property(x => x.InvoiceId).HasColumnName("invoice_id");
            entity.Property(x => x.State).HasColumnName("state").HasConversion<string>().HasMaxLength(16);
            entity.Property(x => x.AttemptCount).HasColumnName("attempt_count");
            entity.Property(x => x.AttemptToken).HasColumnName("attempt_token");
            entity.Property(x => x.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("clock_timestamp()");
            entity.Property(x => x.AvailableAt).HasColumnName("available_at").HasDefaultValueSql("clock_timestamp()");
            entity.Property(x => x.LeaseUntil).HasColumnName("lease_until");
            entity.Property(x => x.FinishedAt).HasColumnName("finished_at");
            entity.Property(x => x.FailureCode).HasColumnName("failure_code").HasMaxLength(64);
            entity.HasOne<Invoice>().WithMany().HasForeignKey(x => x.InvoiceId).OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(x => new { x.InvoiceId, x.CreatedAt, x.Id });
            entity.HasIndex(x => x.InvoiceId, "ux_extraction_active_invoice")
                .HasDatabaseName("ux_extraction_active_invoice").IsUnique().HasFilter("state IN ('Queued', 'Running')");
            entity.HasIndex(x => x.AvailableAt).HasFilter("state = 'Queued'");
            entity.HasIndex(x => x.LeaseUntil).HasFilter("state = 'Running'");
        });

        builder.Entity<ExtractionResult>(entity =>
        {
            entity.ToTable("extraction_results");
            entity.HasKey(x => x.JobId);
            entity.Property(x => x.JobId).HasColumnName("job_id");
            entity.Property(x => x.AttemptToken).HasColumnName("attempt_token");
            entity.Property(x => x.SuggestionJson).HasColumnName("suggestion").HasColumnType("jsonb");
            entity.Property(x => x.Model).HasColumnName("model").HasMaxLength(200);
            entity.Property(x => x.SchemaVersion).HasColumnName("schema_version").HasMaxLength(32);
            entity.Property(x => x.PromptVersion).HasColumnName("prompt_version").HasMaxLength(32);
            entity.Property(x => x.DurationMs).HasColumnName("duration_ms");
            entity.Property(x => x.InputTokens).HasColumnName("input_tokens");
            entity.Property(x => x.OutputTokens).HasColumnName("output_tokens");
            entity.HasOne<ExtractionJob>().WithOne().HasForeignKey<ExtractionResult>(x => x.JobId)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }
}
