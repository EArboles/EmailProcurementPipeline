using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;
using System.IO;

namespace Reporting.Worker.Data;

/// <summary>
/// Фабрика для создания <see cref="ReportingDbContext"/> во время выполнения миграций (dotnet ef).
/// </summary>
public class ReportingDbContextFactory : IDesignTimeDbContextFactory<ReportingDbContext>
{
    /// <inheritdoc />
    public ReportingDbContext CreateDbContext(string[] args)
    {
        // Явно говорим, что мы работаем в окружении Development
        var environment = "Development";

        var builder = new ConfigurationBuilder()
            .SetBasePath(Directory.GetCurrentDirectory())
            .AddJsonFile("appsettings.json", optional: false)
            .AddJsonFile($"appsettings.{environment}.json", optional: true)
            .AddEnvironmentVariables();

        var config = builder.Build();

        var connectionString = config.GetConnectionString("DefaultConnection");
        Console.WriteLine($"Connection string: '{connectionString}'");

        if (string.IsNullOrEmpty(connectionString))
        {
            throw new System.InvalidOperationException("Строка подключения 'DefaultConnection' не найдена.");
        }

        var optionsBuilder = new DbContextOptionsBuilder<ReportingDbContext>();
        optionsBuilder.UseNpgsql(connectionString);

        return new ReportingDbContext(optionsBuilder.Options);
    }
}
