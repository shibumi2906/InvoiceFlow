using InvoiceFlow.Application.Exports;
using InvoiceFlow.Domain.Invoicing;
using Microsoft.EntityFrameworkCore;

namespace InvoiceFlow.Infrastructure.Persistence;

internal static class ExportModel
{
    internal static void Configure(ModelBuilder builder)
    {
        builder.Entity<ExportBatch>(entity =>
        {
            entity.ToTable("export_batches", table => table.HasCheckConstraint("ck_export_batch_contract",
                "format IN ('csv', 'xlsx') AND row_count BETWEEN 1 AND 500"));
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id");
            entity.Property(x => x.ActorId).HasColumnName("actor_id");
            entity.Property(x => x.Format).HasColumnName("format").HasMaxLength(4);
            entity.Property(x => x.RowCount).HasColumnName("row_count");
            entity.Property(x => x.OccurredAt).HasColumnName("occurred_at");
            entity.HasOne<InvoiceFlowUser>().WithMany().HasForeignKey(x => x.ActorId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<ExportBatchInvoice>(entity =>
        {
            entity.ToTable("export_batch_invoices");
            entity.HasKey(x => new { x.BatchId, x.InvoiceId });
            entity.Property(x => x.BatchId).HasColumnName("batch_id");
            entity.Property(x => x.InvoiceId).HasColumnName("invoice_id");
            entity.HasOne<ExportBatch>().WithMany().HasForeignKey(x => x.BatchId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<Invoice>().WithMany().HasForeignKey(x => x.InvoiceId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
