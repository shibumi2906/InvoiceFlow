using InvoiceFlow.Application.Access;
using InvoiceFlow.Domain.Access;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace InvoiceFlow.Infrastructure.Persistence;

public sealed class DatabaseProvisioner(
    InvoiceFlowDbContext db,
    RoleManager<IdentityRole<Guid>> roles,
    UserManager<InvoiceFlowUser> users)
{
    public async Task ApplyAsync(string? demoPassword, CancellationToken cancellationToken)
    {
        await db.Database.MigrateAsync(cancellationToken);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlRawAsync(
            "SELECT id FROM organization_settings WHERE id = 1 FOR UPDATE", cancellationToken);

        foreach (var role in new[] { RoleNames.Operator, RoleNames.Approver, RoleNames.Administrator })
        {
            if (!await roles.RoleExistsAsync(role))
            {
                RequireSuccess(await roles.CreateAsync(new IdentityRole<Guid>(role)), "create role");
            }
        }

        if (demoPassword is not null)
        {
            foreach (var account in DemoAccounts.All)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (await users.FindByEmailAsync(account.Email) is not null)
                {
                    continue;
                }

                var user = new InvoiceFlowUser
                {
                    Id = Guid.NewGuid(),
                    UserName = account.Email,
                    Email = account.Email,
                    EmailConfirmed = true
                };
                RequireSuccess(await users.CreateAsync(user, demoPassword), "create demo user");
                RequireSuccess(await users.AddToRoleAsync(user, account.Role), "assign demo role");
            }
        }

        await transaction.CommitAsync(cancellationToken);
    }

    private static void RequireSuccess(IdentityResult result, string operation)
    {
        if (!result.Succeeded)
        {
            var codes = string.Join(", ", result.Errors.Select(error => error.Code));
            throw new InvalidOperationException($"Could not {operation}: {codes}.");
        }
    }
}
