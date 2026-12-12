using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Procurement.Data.Tests.Factory;

/// <summary>
/// Тесты <see cref="ProcurementDbContextFactory"/>: проверяют, что фабрика корректно создаёт
/// контекст, используя строку подключения из переменных окружения, даже если файлы
/// appsettings.json отсутствуют в каталоге сборки.
/// </summary>
public sealed class ProcurementDbContextFactoryTests
{
    /// <summary>
    /// Тестовая строка подключения (не требует реальной БД, только парсинг).
    /// </summary>
    private const string TestConnectionString = "Host=localhost;Port=5432;Database=test;Username=test;Password=test";

    /// <summary>
    /// Проверяет, что фабрика берёт строку подключения из переменной окружения,
    /// когда файлы конфигурации отсутствуют.
    /// </summary>
    [Fact]
    public void CreateDbContext_EnvironmentVariableSet_UsesIt()
    {
        // Arrange: переменная окружения имеет приоритет над (отсутствующими) файлами
        Environment.SetEnvironmentVariable("ConnectionStrings__DefaultConnection", TestConnectionString);

        try
        {
            ProcurementDbContextFactory factory = new ProcurementDbContextFactory();

            // Act
            using ProcurementDbContext dbContext = factory.CreateDbContext(Array.Empty<string>());

            // Assert: строка подключения взята из переменной окружения
            Assert.NotNull(dbContext);
            Assert.Equal(TestConnectionString, dbContext.Database.GetConnectionString());
        }
        finally
        {
            Environment.SetEnvironmentVariable("ConnectionStrings__DefaultConnection", null);
        }
    }

    /// <summary>
    /// Проверяет, что при отсутствии переменной окружения и файлов конфигурации
    /// фабрика выбрасывает понятное исключение (так как fallback-строки больше нет).
    /// </summary>
    [Fact]
    public void CreateDbContext_NoEnvAndNoConfig_ThrowsInvalidOperationException()
    {
        // Arrange: гарантируем, что переменная окружения не задана
        Environment.SetEnvironmentVariable("ConnectionStrings__DefaultConnection", null);

        ProcurementDbContextFactory factory = new ProcurementDbContextFactory();

        // Act & Assert
        Assert.Throws<InvalidOperationException>(() => factory.CreateDbContext(Array.Empty<string>()));
    }
}
