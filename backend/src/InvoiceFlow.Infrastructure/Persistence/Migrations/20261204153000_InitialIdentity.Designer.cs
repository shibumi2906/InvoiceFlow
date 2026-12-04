using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace InvoiceFlow.Infrastructure.Persistence.Migrations;

[DbContext(typeof(InvoiceFlowDbContext))]
[Migration("20261204153000_InitialIdentity")]
partial class InitialIdentity
{
    protected override void BuildTargetModel(ModelBuilder modelBuilder) => BuildInitialModel(modelBuilder);

    internal static void BuildInitialModel(ModelBuilder modelBuilder)
    {
        modelBuilder
            .HasAnnotation("ProductVersion", "10.0.15")
            .HasAnnotation("Relational:MaxIdentifierLength", 63);

        NpgsqlModelBuilderExtensions.UseIdentityByDefaultColumns(modelBuilder);

        modelBuilder.Entity("Microsoft.AspNetCore.Identity.IdentityRole<System.Guid>", entity =>
        {
            entity.Property<Guid>("Id")
                .ValueGeneratedOnAdd()
                .HasColumnType("uuid");

            entity.Property<string>("Name")
                .HasMaxLength(256)
                .HasColumnType("character varying(256)");

            entity.Property<string>("NormalizedName")
                .HasMaxLength(256)
                .HasColumnType("character varying(256)");

            entity.Property<string>("ConcurrencyStamp")
                .IsConcurrencyToken()
                .HasColumnType("text");

            entity.HasKey("Id");
            entity.HasIndex("NormalizedName").IsUnique().HasDatabaseName("RoleNameIndex");

            entity.ToTable("AspNetRoles");
        });

        modelBuilder.Entity("InvoiceFlow.Infrastructure.Persistence.InvoiceFlowUser", entity =>
        {
            entity.Property<Guid>("Id")
                .ValueGeneratedOnAdd()
                .HasColumnType("uuid");

            entity.Property<bool>("IsActive")
                .HasColumnType("boolean");

            entity.Property<string>("UserName")
                .HasMaxLength(256)
                .HasColumnType("character varying(256)");

            entity.Property<string>("NormalizedUserName")
                .HasMaxLength(256)
                .HasColumnType("character varying(256)");

            entity.Property<string>("Email")
                .IsRequired()
                .HasMaxLength(256)
                .HasColumnType("character varying(256)");

            entity.Property<string>("NormalizedEmail")
                .IsRequired()
                .HasMaxLength(256)
                .HasColumnType("character varying(256)");

            entity.Property<bool>("EmailConfirmed")
                .HasColumnType("boolean");

            entity.Property<string>("PasswordHash")
                .HasColumnType("text");

            entity.Property<string>("SecurityStamp")
                .HasColumnType("text");

            entity.Property<string>("ConcurrencyStamp")
                .IsConcurrencyToken()
                .HasColumnType("text");

            entity.Property<string>("PhoneNumber")
                .HasColumnType("text");

            entity.Property<bool>("PhoneNumberConfirmed")
                .HasColumnType("boolean");

            entity.Property<bool>("TwoFactorEnabled")
                .HasColumnType("boolean");

            entity.Property<DateTimeOffset?>("LockoutEnd")
                .HasColumnType("timestamp with time zone");

            entity.Property<bool>("LockoutEnabled")
                .HasColumnType("boolean");

            entity.Property<int>("AccessFailedCount")
                .HasColumnType("integer");

            entity.HasKey("Id");
            entity.HasIndex("NormalizedEmail").IsUnique().HasDatabaseName("EmailIndex");
            entity.HasIndex("NormalizedUserName").IsUnique().HasDatabaseName("UserNameIndex");

            entity.ToTable("AspNetUsers");
        });

        modelBuilder.Entity("InvoiceFlow.Infrastructure.Persistence.OrganizationSettings", entity =>
        {
            entity.Property<int>("Id")
                .ValueGeneratedNever()
                .HasColumnType("integer")
                .HasColumnName("id");

            entity.HasKey("Id");

            entity.ToTable("organization_settings", table =>
                table.HasCheckConstraint("ck_organization_settings_single_row", "id = 1"));
            entity.HasData(new { Id = 1 });
        });

        modelBuilder.Entity("Microsoft.AspNetCore.Identity.IdentityRoleClaim<System.Guid>", entity =>
        {
            entity.Property<int>("Id")
                .ValueGeneratedOnAdd()
                .HasColumnType("integer");

            NpgsqlPropertyBuilderExtensions.UseIdentityByDefaultColumn(entity.Property<int>("Id"));

            entity.Property<Guid>("RoleId")
                .HasColumnType("uuid");

            entity.Property<string>("ClaimType")
                .HasColumnType("text");

            entity.Property<string>("ClaimValue")
                .HasColumnType("text");

            entity.HasKey("Id");
            entity.HasIndex("RoleId");

            entity.ToTable("AspNetRoleClaims");
        });

        modelBuilder.Entity("Microsoft.AspNetCore.Identity.IdentityUserClaim<System.Guid>", entity =>
        {
            entity.Property<int>("Id")
                .ValueGeneratedOnAdd()
                .HasColumnType("integer");

            NpgsqlPropertyBuilderExtensions.UseIdentityByDefaultColumn(entity.Property<int>("Id"));

            entity.Property<Guid>("UserId")
                .HasColumnType("uuid");

            entity.Property<string>("ClaimType")
                .HasColumnType("text");

            entity.Property<string>("ClaimValue")
                .HasColumnType("text");

            entity.HasKey("Id");
            entity.HasIndex("UserId");

            entity.ToTable("AspNetUserClaims");
        });

        modelBuilder.Entity("Microsoft.AspNetCore.Identity.IdentityUserLogin<System.Guid>", entity =>
        {
            entity.Property<string>("LoginProvider")
                .HasColumnType("text");

            entity.Property<string>("ProviderKey")
                .HasColumnType("text");

            entity.Property<string>("ProviderDisplayName")
                .HasColumnType("text");

            entity.Property<Guid>("UserId")
                .HasColumnType("uuid");

            entity.HasKey("LoginProvider", "ProviderKey");
            entity.HasIndex("UserId");

            entity.ToTable("AspNetUserLogins");
        });

        modelBuilder.Entity("Microsoft.AspNetCore.Identity.IdentityUserRole<System.Guid>", entity =>
        {
            entity.Property<Guid>("UserId")
                .HasColumnType("uuid");

            entity.Property<Guid>("RoleId")
                .HasColumnType("uuid");

            entity.HasKey("UserId", "RoleId");
            entity.HasIndex("RoleId");

            entity.ToTable("AspNetUserRoles");
        });

        modelBuilder.Entity("Microsoft.AspNetCore.Identity.IdentityUserToken<System.Guid>", entity =>
        {
            entity.Property<Guid>("UserId")
                .HasColumnType("uuid");

            entity.Property<string>("LoginProvider")
                .HasColumnType("text");

            entity.Property<string>("Name")
                .HasColumnType("text");

            entity.Property<string>("Value")
                .HasColumnType("text");

            entity.HasKey("UserId", "LoginProvider", "Name");

            entity.ToTable("AspNetUserTokens");
        });

        modelBuilder.Entity("Microsoft.AspNetCore.Identity.IdentityRoleClaim<System.Guid>", entity =>
        {
            entity.HasOne("Microsoft.AspNetCore.Identity.IdentityRole<System.Guid>", null)
                .WithMany()
                .HasForeignKey("RoleId")
                .OnDelete(DeleteBehavior.Cascade)
                .IsRequired();
        });

        modelBuilder.Entity("Microsoft.AspNetCore.Identity.IdentityUserClaim<System.Guid>", entity =>
        {
            entity.HasOne("InvoiceFlow.Infrastructure.Persistence.InvoiceFlowUser", null)
                .WithMany()
                .HasForeignKey("UserId")
                .OnDelete(DeleteBehavior.Cascade)
                .IsRequired();
        });

        modelBuilder.Entity("Microsoft.AspNetCore.Identity.IdentityUserLogin<System.Guid>", entity =>
        {
            entity.HasOne("InvoiceFlow.Infrastructure.Persistence.InvoiceFlowUser", null)
                .WithMany()
                .HasForeignKey("UserId")
                .OnDelete(DeleteBehavior.Cascade)
                .IsRequired();
        });

        modelBuilder.Entity("Microsoft.AspNetCore.Identity.IdentityUserRole<System.Guid>", entity =>
        {
            entity.HasOne("Microsoft.AspNetCore.Identity.IdentityRole<System.Guid>", null)
                .WithMany()
                .HasForeignKey("RoleId")
                .OnDelete(DeleteBehavior.Cascade)
                .IsRequired();

            entity.HasOne("InvoiceFlow.Infrastructure.Persistence.InvoiceFlowUser", null)
                .WithMany()
                .HasForeignKey("UserId")
                .OnDelete(DeleteBehavior.Cascade)
                .IsRequired();
        });

        modelBuilder.Entity("Microsoft.AspNetCore.Identity.IdentityUserToken<System.Guid>", entity =>
        {
            entity.HasOne("InvoiceFlow.Infrastructure.Persistence.InvoiceFlowUser", null)
                .WithMany()
                .HasForeignKey("UserId")
                .OnDelete(DeleteBehavior.Cascade)
                .IsRequired();
        });
    }
}
