using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;

namespace Procurement.Data;

/// <summary>
/// Фабрика для создания <see cref="ProcurementDbContext"/> во время выполнения миграций (dotnet ef).
/// </summary>
/// <remarks>
/// Строка подключения ищется в следующем порядке:
/// <list type="number">
/// <item>переменная окружения <c>ConnectionStrings__DefaultConnection</c>;</item>
/// <item>файлы <c>appsettings.json</c> / <c>appsettings.Development.json</c> в рабочем каталоге,
/// каталоге сборки или в <c>src/Procurement.Data</c>;</item>
/// <item>строка подключения по умолчанию (без пароля) — для генерации миграций, когда БД не нужна.</item>
/// </list>
/// </remarks>
public class ProcurementDbContextFactory : IDesignTimeDbContextFactory<ProcurementDbContext>
{
    /// <summary>
    /// Имя строки подключения в конфигурации.
    /// </summary>
    private const string ConnectionStringName = "DefaultConnection";

    /// <summary>
    /// Имя переменной окружения со строкой подключения (стандартный формат конфигурации .NET).
    /// </summary>
    private const string ConnectionStringEnvironmentVariable = "ConnectionStrings__DefaultConnection";

    /// <summary>
    /// Строка подключения по умолчанию, используемая только для генерации миграций
    /// (без пароля: генерация не открывает соединение с БД).
    /// </summary>
    private const string FallbackConnectionString =
        "Host=localhost;Port=15432;Database=procurement_db;Username=procurement_admin";

    /// <inheritdoc />
    public ProcurementDbContext CreateDbContext(string[] args)
    {
        string connectionString = ResolveConnectionString();

        Console.WriteLine($"Procurement.Data: строка подключения для миграций: '{connectionString}'");

        var optionsBuilder = new DbContextOptionsBuilder<ProcurementDbContext>();
        optionsBuilder.UseNpgsql(connectionString);

        return new ProcurementDbContext(optionsBuilder.Options);
    }

    /// <summary>
    /// Определяет строку подключения для design-time операций.
    /// </summary>
    /// <returns>Строка подключения к базе данных PostgreSQL.</returns>
    private static string ResolveConnectionString()
    {
        string? fromEnvironment = Environment.GetEnvironmentVariable(ConnectionStringEnvironmentVariable);

        if (!string.IsNullOrWhiteSpace(fromEnvironment))
        {
            return fromEnvironment;
        }

        foreach (string directory in CandidateDirectories())
        {
            string? fromConfiguration = ReadConnectionString(directory);

            if (!string.IsNullOrWhiteSpace(fromConfiguration))
            {
                return fromConfiguration;
            }
        }

        return FallbackConnectionString;
    }

    /// <summary>
    /// Каталоги, в которых может находиться файл конфигурации со строкой подключения.
    /// </summary>
    /// <returns>Последовательность абсолютных путей к каталогам.</returns>
    private static IEnumerable<string> CandidateDirectories()
    {
        string currentDirectory = Directory.GetCurrentDirectory();

        yield return currentDirectory;
        yield return AppContext.BaseDirectory;
        yield return Path.Combine(currentDirectory, "src", "Procurement.Data");
    }

    /// <summary>
    /// Читает строку подключения из файлов настроек указанного каталога.
    /// </summary>
    /// <param name="directory">Каталог, в котором ожидаются <c>appsettings.json</c> и <c>appsettings.Development.json</c>.</param>
    /// <returns>Строка подключения либо <c>null</c>, если файлы отсутствуют или строка не задана.</returns>
    private static string? ReadConnectionString(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return null;
        }

        IConfigurationRoot configuration = new ConfigurationBuilder()
            .SetBasePath(directory)
            .AddJsonFile("appsettings.json", optional: true)
            .AddJsonFile("appsettings.Development.json", optional: true)
            .Build();

        return configuration.GetConnectionString(ConnectionStringName);
    }
}
