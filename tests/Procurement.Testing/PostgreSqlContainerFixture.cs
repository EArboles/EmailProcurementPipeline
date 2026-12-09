using System.Globalization;

using Microsoft.EntityFrameworkCore;

using Testcontainers.PostgreSql;

using Procurement.Data;

using Xunit;

namespace Procurement.Testing;

/// <summary>
/// Общий фикстур интеграционных тестов: поднимает контейнер PostgreSQL (Testcontainers),
/// применяет миграции EF Core и выдаёт контексты БД, работающие с реальным PostgreSQL.
/// Контейнер один на тестовую сборку (через <c>ICollectionFixture</c>), поэтому схема проверяется
/// на настоящих ограничениях СУБД (уникальные индексы, каскадное удаление).
/// </summary>
public sealed class PostgreSqlContainerFixture : IAsyncLifetime
{
    /// <summary>
    /// Образ PostgreSQL. Версия совпадает с версией из <c>docker-compose.yml</c> и CI.
    /// </summary>
    private const string PostgreSqlImage = "postgres:16-alpine";

    /// <summary>
    /// Контейнер PostgreSQL, поднимаемый на время жизни фикстуры.
    /// </summary>
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder()
        .WithImage(PostgreSqlImage)
        .Build();

    /// <summary>
    /// Строка подключения к запущенному контейнеру PostgreSQL.
    /// </summary>
    public string ConnectionString => _container.GetConnectionString();

    /// <summary>
    /// Запускает контейнер PostgreSQL и применяет миграции <see cref="ProcurementDbContext"/>,
    /// чтобы тесты работали с той же схемой, что и развёрнутая система (ТЗ §8).
    /// </summary>
    /// <returns>Задача, завершающаяся после готовности БД.</returns>
    public async Task InitializeAsync()
    {
        await _container.StartAsync();

        await using ProcurementDbContext dbContext = CreateDbContext();
        await dbContext.Database.MigrateAsync();
    }

    /// <summary>
    /// Создаёт новый контекст БД, подключённый к тестовому контейнеру PostgreSQL.
    /// </summary>
    /// <returns>Контекст <see cref="ProcurementDbContext"/>.</returns>
    public ProcurementDbContext CreateDbContext()
    {
        DbContextOptions<ProcurementDbContext> options = new DbContextOptionsBuilder<ProcurementDbContext>()
            .UseNpgsql(ConnectionString)
            .Options;

        return new ProcurementDbContext(options);
    }

    /// <summary>
    /// Опции контекста БД тестового контейнера — для регистрации в DI
    /// (например, при запуске задач Reporting.Worker).
    /// </summary>
    /// <returns>Опции контекста <see cref="ProcurementDbContext"/>.</returns>
    public DbContextOptions<ProcurementDbContext> CreateDbContextOptions() =>
        new DbContextOptionsBuilder<ProcurementDbContext>()
            .UseNpgsql(ConnectionString)
            .Options;

    /// <summary>
    /// Очищает все таблицы тестовой БД, чтобы тесты не влияли друг на друга.
    /// </summary>
    /// <returns>Задача, завершающаяся после очистки.</returns>
    public async Task ResetDatabaseAsync()
    {
        await using ProcurementDbContext dbContext = CreateDbContext();

        await dbContext.Database.ExecuteSqlRawAsync(
            "TRUNCATE TABLE attachments, reports, procurements, emails RESTART IDENTITY CASCADE");
    }

    /// <summary>
    /// Останавливает и удаляет контейнер PostgreSQL.
    /// </summary>
    /// <returns>Задача, завершающаяся после остановки контейнера.</returns>
    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    /// <summary>
    /// Формирует номер закупки для теста по формату из ТЗ §6
    /// (<c>ЗК-2024-XXXXXX</c>), где цифровая часть уникальна в пределах процесса.
    /// </summary>
    /// <param name="prefix">Префикс номера (например, <c>ЗК</c>).</param>
    /// <returns>Уникальный номер закупки.</returns>
    public static string CreateUniqueProcurementNumber(string prefix = "ЗК")
    {
        int sequence = Interlocked.Increment(ref _numberSequence);
        int suffix = (int)(DateTime.UtcNow.Ticks % 10000 * 100 + sequence % 100);

        return string.Create(
            CultureInfo.InvariantCulture,
            $"{prefix}-2024-{suffix:D6}");
    }

    /// <summary>
    /// Счётчик для гарантии уникальности номеров закупок внутри процесса тестов.
    /// </summary>
    private static int _numberSequence;
}
