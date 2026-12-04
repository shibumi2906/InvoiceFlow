using System.Text.Json;
using InvoiceFlow.Application.Access;
using InvoiceFlow.Application.Invoicing;
using InvoiceFlow.Domain.Access;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace InvoiceFlow.Infrastructure.Persistence;

public sealed class UserDirectory(InvoiceFlowDbContext db, UserManager<InvoiceFlowUser> users, IWorkflowStore workflow,
    TimeProvider clock) : IUserDirectory
{
    public async Task<Page<DirectoryUser>> ListAsync(string? search, bool? isActive, PageRequest page, CancellationToken ct)
    {
        var query = db.Users.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = users.NormalizeEmail(search);
            query = query.Where(user => user.NormalizedEmail!.Contains(term));
        }
        if (isActive is { } active)
            query = query.Where(user => user.IsActive == active);

        var total = await query.CountAsync(ct);
        var records = await query.OrderBy(user => user.NormalizedEmail).ThenBy(user => user.Id)
            .Skip(page.Offset).Take(page.PageSize).ToListAsync(ct);
        var ids = records.Select(user => user.Id).ToArray();
        var roles = await (from membership in db.UserRoles
                           join role in db.Roles on membership.RoleId equals role.Id
                           where ids.Contains(membership.UserId)
                           select new { membership.UserId, role.Name }).ToListAsync(ct);
        var membershipByUser = roles.ToLookup(role => role.UserId, role => role.Name!);
        return new(records.Select(user => Profile(user, membershipByUser[user.Id])).ToArray(), page.Page, page.PageSize, total);
    }

    public async Task<DirectoryUser> CreateAsync(string email, string password, string[] roles, Guid actor, CancellationToken ct)
    {
        await using var transaction = await workflow.LockAsync(ct);
        await RequireAdministratorAsync(actor);
        ValidateRoles(roles, true);
        if (await users.FindByEmailAsync(email) is not null)
            throw Conflict("email_in_use", "This email is already in use.");

        var user = new InvoiceFlowUser { Id = Guid.NewGuid(), Email = email, UserName = email, EmailConfirmed = true };
        RequireSuccess(await users.CreateAsync(user, password));
        RequireSuccess(await users.AddToRolesAsync(user, roles));
        var result = Profile(user, roles);
        Audit(actor, result.Id, "UserCreated", new { after = result });
        await transaction.CommitAsync(ct);
        return result;
    }

    public async Task<DirectoryUser> ChangeAsync(Guid id, bool? isActive, string[]? roles, Guid actor, CancellationToken ct)
    {
        await using var transaction = await workflow.LockAsync(ct);
        await RequireAdministratorAsync(actor);
        var user = await db.Users.SingleOrDefaultAsync(account => account.Id == id, ct)
            ?? throw new WorkflowException(WorkflowFailure.Missing, "not_found", "Resource not found.");
        var currentRoles = await users.GetRolesAsync(user);
        var nextRoles = roles ?? currentRoles.ToArray();
        var nextActive = isActive ?? user.IsActive;
        ValidateRoles(nextRoles, nextActive);
        var removesAdmin = user.IsActive && currentRoles.Contains(RoleNames.Administrator)
            && (!nextActive || !nextRoles.Contains(RoleNames.Administrator));
        if (removesAdmin && !await AnotherActiveAdministratorAsync(id, ct))
            throw Conflict("last_active_admin", "Keep at least one active administrator.");

        var removed = currentRoles.Except(nextRoles, StringComparer.Ordinal).ToArray();
        var added = nextRoles.Except(currentRoles, StringComparer.Ordinal).ToArray();
        var before = Profile(user, currentRoles);
        if (removed.Length == 0 && added.Length == 0 && nextActive == user.IsActive)
            return before;

        if (removed.Length != 0)
            RequireSuccess(await users.RemoveFromRolesAsync(user, removed));
        if (added.Length != 0)
            RequireSuccess(await users.AddToRolesAsync(user, added));
        user.IsActive = nextActive;
        RequireSuccess(await users.UpdateSecurityStampAsync(user));
        var after = Profile(user, nextRoles);
        Audit(actor, id, "UserAccessChanged", new { before, after });
        await transaction.CommitAsync(ct);
        return after;
    }

    private async Task RequireAdministratorAsync(Guid actor)
    {
        var user = await users.FindByIdAsync(actor.ToString());
        if (user?.IsActive != true || !await users.IsInRoleAsync(user, RoleNames.Administrator))
            throw new WorkflowException(WorkflowFailure.Forbidden, "forbidden", "You do not have access to this operation.");
    }

    private async Task<bool> AnotherActiveAdministratorAsync(Guid id, CancellationToken ct)
    {
        var admin = users.NormalizeName(RoleNames.Administrator);
        return await (from user in db.Users
                      join membership in db.UserRoles on user.Id equals membership.UserId
                      join role in db.Roles on membership.RoleId equals role.Id
                      where user.Id != id && user.IsActive && role.NormalizedName == admin
                      select user.Id).AnyAsync(ct);
    }

    private static void ValidateRoles(string[] roles, bool active)
    {
        if ((active && roles.Length == 0) || roles.Distinct(StringComparer.Ordinal).Count() != roles.Length
            || roles.Any(role => role is not (RoleNames.Operator or RoleNames.Approver or RoleNames.Administrator)))
            throw new WorkflowException(WorkflowFailure.Validation, "user_validation_failed",
                "Select valid, unique roles and give active users at least one role.");
    }

    private static void RequireSuccess(IdentityResult result)
    {
        if (result.Succeeded)
            return;
        var errors = result.Errors.ToArray();
        if (errors.Any(error => error.Code is "DuplicateEmail" or "DuplicateUserName"))
            throw Conflict("email_in_use", "This email is already in use.");

        throw new WorkflowException(WorkflowFailure.Validation, "user_validation_failed", "Check the account details.")
        {
            Extensions = new Dictionary<string, object?>
            {
                ["errors"] = errors.Select(error => new
                {
                    path = error.Code.StartsWith("Password", StringComparison.Ordinal) ? "/initialPassword" : "/email",
                    code = error.Code, message = error.Description, severity = "error"
                }).ToArray()
            }
        };
    }

    private static DirectoryUser Profile(InvoiceFlowUser user, IEnumerable<string> roles) =>
        new(user.Id, user.Email!, user.IsActive, roles.Order(StringComparer.Ordinal).ToArray());

    private void Audit(Guid actor, Guid id, string action, object changes) =>
        workflow.AddAudit(new(Guid.NewGuid(), clock.GetUtcNow(), actor, "User", action, "User", id,
            JsonSerializer.Serialize(changes, JsonSerializerOptions.Web)));

    private static WorkflowException Conflict(string code, string message) =>
        new(WorkflowFailure.Conflict, code, message);
}
