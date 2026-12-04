using InvoiceFlow.Domain.Access;

namespace InvoiceFlow.Application.Access;

public sealed record DemoAccount(string Email, string Role);

public static class DemoAccounts
{
    public static IReadOnlyList<DemoAccount> All { get; } = Array.AsReadOnly<DemoAccount>(
    [
        new("operator@example.test", RoleNames.Operator),
        new("approver@example.test", RoleNames.Approver),
        new("admin@example.test", RoleNames.Administrator)
    ]);
}
