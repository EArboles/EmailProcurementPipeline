using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;

namespace Procurement.Data;

/// <summary>
/// Фабрика для создания <see cref="ProcurementDbContext"/> во время выполнения миграций (dotnet ef).
/// Ищет <c>appsettings.json</c> и <c>appsettings.Development.json</c>, поднимаясь от каталога сборки вверх.
/// </summary>
public class ProcurementDbContextFactory : IDesignTimeDbContextFactory<ProcurementDbContext>
{
    /// <inheritdoc />
    public ProcurementDbContext CreateDbContext(string[] args)
    {
        IConfigurationRoot configuration = BuildConfiguration();
        string? connectionString = configuration.GetConnectionString("DefaultConnection");

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "Не найдена строка подключения 'ConnectionStrings:DefaultConnection'. " +
                "Убедитесь, что appsettings.Development.json (или appsettings.json) содержит строку подключения.");
        }

        DbContextOptions<ProcurementDbContext> options = new DbContextOptionsBuilder<ProcurementDbContext>()
            .UseNpgsql(connectionString)
            .Options;

        return new ProcurementDbContext(options);
    }

    /// <summary>
    /// Строит конфигурацию, поднимаясь по дереву каталогов от каталога сборки
    /// до первого каталога, где найден <c>appsettings.json</c> или <c>appsettings.Development.json</c>.
    /// </summary>
    private static IConfigurationRoot BuildConfiguration()
    {
        string? directory = AppContext.BaseDirectory;

        while (!string.IsNullOrEmpty(directory))
        {
            if (File.Exists(Path.Combine(directory, "appsettings.json")) ||
                File.Exists(Path.Combine(directory, "appsettings.Development.json")))
            {
                return new ConfigurationBuilder()
                    .SetBasePath(directory)
                    .AddJsonFile("appsettings.json", optional: true)
                    .AddJsonFile("appsettings.Development.json", optional: true)
                    .AddEnvironmentVariables()
                    .Build();
            }

            directory = Directory.GetParent(directory)?.FullName;
        }

        throw new InvalidOperationException(
            "Не найден appsettings.json или appsettings.Development.json ни в каталоге сборки, ни в родительских каталогах. " +
            "Убедитесь, что вы запускаете команду dotnet ef из корня решения или из папки проекта.");
    }
}