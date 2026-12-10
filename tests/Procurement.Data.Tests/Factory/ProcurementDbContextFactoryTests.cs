using Microsoft.EntityFrameworkCore;
using Procurement.Testing;

namespace Procurement.Data.Tests.Factory;

/// <summary>
/// Юнит-тесты <see cref="ProcurementDbContextFactory"/>: проверяют порядок поиска строки подключения
/// для design-time операций (dotnet ef) — переменная окружения, затем файлы конфигурации,
/// затем значение по умолчанию (ТЗ §8).
/// </summary>
/// <remarks>
/// Тесты меняют глобальное состояние процесса (<see cref="Environment"/> и текущий каталог),
/// поэтому входят в коллекцию <see cref="PostgreSqlCollection"/> без параллельного выполнения.
/// </remarks>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Integration")]
public sealed class ProcurementDbContextFactoryTests
{
    /// <summary>
    /// Имя переменной окружения со строкой подключения (стандартный формат конфигурации .NET).
    /// </summary>
    private const string ConnectionStringEnvironmentVariable = "ConnectionStrings__DefaultConnection";

    /// <summary>
    /// Строка подключения по умолчанию, используемая фабрикой, когда переменная окружения
    /// и файлы конфигурации отсутствуют.
    /// </summary>
    private const string FallbackConnectionString =
        "Host=localhost;Port=15432;Database=procurement_db;Username=procurement_admin";

    /// <summary>
    /// При заданной переменной окружения фабрика должна использовать именно её,
    /// игнорируя файлы <c>appsettings.json</c>.
    /// </summary>
    [Fact]
    public void CreateDbContext_EnvironmentVariableSet_UsesIt()
    {
        string? previousValue = Environment.GetEnvironmentVariable(ConnectionStringEnvironmentVariable);
        const string expectedConnectionString = "Host=env-host;Port=6000;Database=env_db;Username=env_user";

        try
        {
            Environment.SetEnvironmentVariable(ConnectionStringEnvironmentVariable, expectedConnectionString);

            ProcurementDbContextFactory factory = new();
            using ProcurementDbContext dbContext = factory.CreateDbContext([]);

            Assert.Equal(expectedConnectionString, dbContext.Database.GetConnectionString());
        }
        finally
        {
            Environment.SetEnvironmentVariable(ConnectionStringEnvironmentVariable, previousValue);
        }
    }

    /// <summary>
    /// Без переменной окружения, без файлов конфигурации в рабочем каталоге и без каталога
    /// <c>src/Procurement.Data</c> фабрика должна вернуть строку подключения по умолчанию.
    /// </summary>
    [Fact]
    public void CreateDbContext_NoEnvAndNoConfig_UsesFallback()
    {
        string previousDirectory = Directory.GetCurrentDirectory();
        string? previousValue = Environment.GetEnvironmentVariable(ConnectionStringEnvironmentVariable);

        using TemporaryDirectory emptyDirectory = new("ProcurementDbFactoryTests");

        try
        {
            // Пустой каталог: в нём нет appsettings.json и нет подкаталога src/Procurement.Data,
            // поэтому реальные настройки репозитория на результат не влияют.
            Directory.SetCurrentDirectory(emptyDirectory.Path);
            Environment.SetEnvironmentVariable(ConnectionStringEnvironmentVariable, null);

            ProcurementDbContextFactory factory = new();
            using ProcurementDbContext dbContext = factory.CreateDbContext([]);

            Assert.Equal(FallbackConnectionString, dbContext.Database.GetConnectionString());
        }
        finally
        {
            Directory.SetCurrentDirectory(previousDirectory);
            Environment.SetEnvironmentVariable(ConnectionStringEnvironmentVariable, previousValue);
        }
    }
}
