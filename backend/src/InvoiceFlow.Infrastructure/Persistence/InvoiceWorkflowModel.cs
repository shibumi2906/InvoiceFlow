using System.Text.Json;
using System.Text.RegularExpressions;
using InvoiceFlow.Application.Invoicing;
using InvoiceFlow.Domain.Invoicing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace InvoiceFlow.Infrastructure.Persistence;

internal static partial class InvoiceWorkflowModel
{
    internal const string BusinessKey = "ux_invoices_confirmed_supplier_number";

    internal static void Configure(ModelBuilder builder)
    {
        builder.Entity<Supplier>(entity =>
        {
            entity.ToTable("suppliers");
            entity.Property(x => x.Name).HasMaxLength(200);
            entity.Property(x => x.Country).HasMaxLength(100);
            entity.Property(x => x.TaxId).HasMaxLength(100);
            entity.Property(x => x.Email).HasMaxLength(256);
            entity.Property(x => x.Phone).HasMaxLength(100);
            entity.Property(x => x.Version).IsConcurrencyToken();
        });
        builder.Entity<DocumentFile>(entity =>
        {
            entity.ToTable("document_files");
            entity.Property(x => x.Sha256).HasMaxLength(64);
            entity.HasIndex(x => x.Sha256).IsUnique();
            entity.Property(x => x.Name).HasMaxLength(255);
            entity.Property(x => x.ContentType).HasMaxLength(32);
        });
        builder.Entity<Invoice>(entity =>
        {
            entity.ToTable("invoices", table => table.HasCheckConstraint("ck_invoices_confirmed_fields",
                """
                status NOT IN ('PendingApproval', 'Approved') OR (
                    supplier_id IS NOT NULL AND normalized_invoice_number IS NOT NULL AND invoice_date IS NOT NULL
                    AND currency IS NOT NULL AND net_amount IS NOT NULL AND tax_amount IS NOT NULL AND gross_amount IS NOT NULL
                    AND (status <> 'Approved' OR approved_supplier_name IS NOT NULL))
                """));
            entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(32);
            entity.Property(x => x.Version).IsConcurrencyToken();
            entity.Property(x => x.InvoiceNumber).HasMaxLength(200);
            // Unicode normalization and case conversion can expand the display form.
            entity.Property(x => x.NormalizedInvoiceNumber).HasMaxLength(600);
            entity.Property(x => x.Currency).HasMaxLength(3);
            entity.Property(x => x.NetAmount).HasPrecision(20, 2);
            entity.Property(x => x.TaxAmount).HasPrecision(20, 2);
            entity.Property(x => x.GrossAmount).HasPrecision(20, 2);
            entity.Property(x => x.ApprovedSupplierName).HasMaxLength(200);
            entity.Property(x => x.ReconciliationComment).HasMaxLength(1000);
            entity.Property(x => x.Lines).HasColumnType("jsonb")
                .HasConversion(value => JsonSerializer.Serialize(value, (JsonSerializerOptions?)null),
                    value => JsonSerializer.Deserialize<InvoiceLine[]>(value, (JsonSerializerOptions?)null)!,
                    new ValueComparer<InvoiceLine[]>((left, right) => left!.SequenceEqual(right!),
                        value => value.Aggregate(0, (hash, line) => HashCode.Combine(hash, line)),
                        value => value.ToArray()));
            entity.HasOne<DocumentFile>().WithOne().HasForeignKey<Invoice>(x => x.FileId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<InvoiceFlowUser>().WithMany().HasForeignKey(x => x.UploadedBy).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<Supplier>().WithMany().HasForeignKey(x => x.SupplierId).OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(x => new { x.SupplierId, x.NormalizedInvoiceNumber });
            entity.HasIndex(x => new { x.SupplierId, x.NormalizedInvoiceNumber }, BusinessKey)
                .HasDatabaseName(BusinessKey).IsUnique().HasFilter("status IN ('PendingApproval', 'Approved')");
            entity.HasIndex(x => new { x.InvoiceDate, x.Currency, x.GrossAmount });
            entity.HasIndex(x => new { x.UploadedAt, x.Id });
        });
        builder.Entity<DuplicateResolution>(entity =>
        {
            entity.ToTable("duplicate_resolutions", table =>
                table.HasCheckConstraint("ck_duplicate_resolution_order", "first_invoice_id < second_invoice_id"));
            entity.HasIndex(x => new { x.FirstInvoiceId, x.SecondInvoiceId, x.FirstRevision, x.SecondRevision }).IsUnique();
            entity.HasOne<Invoice>().WithMany().HasForeignKey(x => x.FirstInvoiceId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<Invoice>().WithMany().HasForeignKey(x => x.SecondInvoiceId).OnDelete(DeleteBehavior.Restrict);
            entity.Property(x => x.Comment).HasMaxLength(1000);
        });
        builder.Entity<ApprovalDecision>(entity =>
        {
            entity.ToTable("approval_decisions");
            entity.HasOne<Invoice>().WithMany().HasForeignKey(x => x.InvoiceId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<InvoiceFlowUser>().WithMany().HasForeignKey(x => x.ActorId).OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(x => new { x.InvoiceId, x.OccurredAt, x.Id });
            entity.Property(x => x.Decision).HasMaxLength(32);
            entity.Property(x => x.Comment).HasMaxLength(1000);
        });
        builder.Entity<AuditEvent>(entity =>
        {
            entity.ToTable("audit_events");
            entity.HasOne<InvoiceFlowUser>().WithMany().HasForeignKey(x => x.ActorId).OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(x => new { x.OccurredAt, x.Id });
            entity.HasIndex(x => new { x.EntityType, x.EntityId, x.OccurredAt });
            entity.Property(x => x.ActorType).HasMaxLength(32);
            entity.Property(x => x.Action).HasMaxLength(64);
            entity.Property(x => x.EntityType).HasMaxLength(32);
            entity.Property(x => x.Changes).HasColumnType("jsonb");
        });

        foreach (var type in new[] { typeof(Invoice), typeof(Supplier), typeof(DocumentFile),
                     typeof(DuplicateResolution), typeof(ApprovalDecision), typeof(AuditEvent) })
        {
            foreach (var property in builder.Entity(type).Metadata.GetProperties())
                property.SetColumnName(WordBoundary().Replace(property.Name, "_$1").ToLowerInvariant());
        }
    }

    [GeneratedRegex("(?<!^)([A-Z])")]
    private static partial Regex WordBoundary();
}
