using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace StayHub.Catalog.Dal;

/// <summary>
/// Фабрика для інструментів dotnet-ef (migrations add / script) — дозволяє створювати міграції
/// без запуску API. Рядок підключення: змінна ConnectionStrings__CatalogDb або локальний SQL Server.
/// </summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<CatalogDbContext>
{
    public CatalogDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__CatalogDb")
            ?? "Server=localhost,1433;Database=StayHub_CatalogEf;User Id=sa;Password=StayHub_Dev_Passw0rd!;TrustServerCertificate=True";

        var options = new DbContextOptionsBuilder<CatalogDbContext>()
            .UseSqlServer(connectionString, sql => sql.MigrationsAssembly(typeof(CatalogDbContext).Assembly.FullName))
            .Options;
        return new CatalogDbContext(options);
    }
}
