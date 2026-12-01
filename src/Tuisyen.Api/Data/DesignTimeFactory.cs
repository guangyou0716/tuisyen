using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Tuisyen.Api.Data;

/// <summary>Used only by <c>dotnet ef migrations add</c>, which does not connect to a database.</summary>
public sealed class DesignTimeFactory : IDesignTimeDbContextFactory<TuisyenDb>
{
    public TuisyenDb CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<TuisyenDb>()
            .UseNpgsql("Host=localhost;Database=tuisyen_design")
            .UseSnakeCaseNamingConvention()
            .Options);
}
