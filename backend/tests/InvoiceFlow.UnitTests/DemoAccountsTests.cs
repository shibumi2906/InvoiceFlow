using InvoiceFlow.Application.Access;
using InvoiceFlow.Domain.Access;
using Xunit;

namespace InvoiceFlow.UnitTests;

public sealed class DemoAccountsTests
{
    [Fact]
    public void EachRoleHasItsOwnDemoIdentity()
    {
        Assert.Equal(
            new[] { RoleNames.Administrator, RoleNames.Approver, RoleNames.Operator },
            DemoAccounts.All.Select(account => account.Role).Order(StringComparer.Ordinal));
        Assert.Equal(3, DemoAccounts.All.Select(account => account.Email).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(DemoAccounts.All, account => Assert.EndsWith("@example.test", account.Email));
    }
}
