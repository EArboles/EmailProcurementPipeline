using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;
using System.IO;

namespace Storage.Worker.Data;

/// <summary>
/// Фабрика для создания StorageDbContext во время выполнения миграций (dotnet ef).
/// </summary>
public class StorageDbContextFactory : IDesignTimeDbContextFactory<StorageDbContext>
{
    public StorageDbContext CreateDbContext(string[] args)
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

        var optionsBuilder = new DbContextOptionsBuilder<StorageDbContext>();
        optionsBuilder.UseNpgsql(connectionString);

        return new StorageDbContext(optionsBuilder.Options);
    }
}