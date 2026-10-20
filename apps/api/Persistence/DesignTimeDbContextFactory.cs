using CspCommerce.Api.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace CspCommerce.Api.Persistence;

/// <summary>Used only by <c>dotnet ef</c> to build migrations; never connects to a database.</summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=cspch_design")
            .Options;
        return new AppDbContext(options, new SystemUser(), TimeProvider.System);
    }

    private sealed class SystemUser : ICurrentUser
    {
        public Guid? ObjectId => null;
        public bool IsPartnerStaff => true;
        public string? CorrelationId => null;
    }
}
