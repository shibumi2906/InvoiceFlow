using Microsoft.AspNetCore.Identity;

namespace InvoiceFlow.Infrastructure.Persistence;

public sealed class InvoiceFlowUser : IdentityUser<Guid>
{
    public bool IsActive { get; set; } = true;
}
