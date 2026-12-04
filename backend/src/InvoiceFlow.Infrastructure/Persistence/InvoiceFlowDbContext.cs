using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using InvoiceFlow.Application.Invoicing;
using InvoiceFlow.Domain.Invoicing;
using InvoiceFlow.Application.Extraction;
using InvoiceFlow.Application.Exports;

namespace InvoiceFlow.Infrastructure.Persistence;

public sealed class InvoiceFlowDbContext(DbContextOptions<InvoiceFlowDbContext> options)
    : IdentityDbContext<InvoiceFlowUser, IdentityRole<Guid>, Guid>(options)
{
    public DbSet<Invoice> Invoices => Set<Invoice>();
    public DbSet<Supplier> Suppliers => Set<Supplier>();
    public DbSet<DocumentFile> DocumentFiles => Set<DocumentFile>();
    public DbSet<DuplicateResolution> DuplicateResolutions => Set<DuplicateResolution>();
    public DbSet<ApprovalDecision> ApprovalDecisions => Set<ApprovalDecision>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();
    public DbSet<ExtractionJob> ExtractionJobs => Set<ExtractionJob>();
    public DbSet<ExtractionResult> ExtractionResults => Set<ExtractionResult>();
    public DbSet<ExportBatch> ExportBatches => Set<ExportBatch>();
    public DbSet<ExportBatchInvoice> ExportBatchInvoices => Set<ExportBatchInvoice>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.Entity<InvoiceFlowUser>(entity =>
        {
            entity.HasIndex(user => user.NormalizedEmail).IsUnique();
            entity.Property(user => user.Email).IsRequired();
            entity.Property(user => user.NormalizedEmail).IsRequired();
        });

        builder.Entity<OrganizationSettings>(entity =>
        {
            entity.ToTable("organization_settings", table =>
                table.HasCheckConstraint("ck_organization_settings_single_row", "id = 1"));
            entity.HasKey(settings => settings.Id);
            entity.Property(settings => settings.Id).HasColumnName("id").ValueGeneratedNever();
            entity.HasData(new OrganizationSettings { Id = 1 });
        });
        InvoiceWorkflowModel.Configure(builder);
        ExtractionModel.Configure(builder);
        ExportModel.Configure(builder);
    }
}
