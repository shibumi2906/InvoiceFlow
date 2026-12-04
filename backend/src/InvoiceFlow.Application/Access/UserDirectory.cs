using InvoiceFlow.Application.Invoicing;

namespace InvoiceFlow.Application.Access;

public sealed record DirectoryUser(Guid Id, string Email, bool IsActive, IReadOnlyList<string> Roles);

public interface IUserDirectory
{
    Task<Page<DirectoryUser>> ListAsync(string? search, bool? isActive, PageRequest page, CancellationToken ct);
    Task<DirectoryUser> CreateAsync(string email, string password, string[] roles, Guid actor, CancellationToken ct);
    Task<DirectoryUser> ChangeAsync(Guid id, bool? isActive, string[]? roles, Guid actor, CancellationToken ct);
}
