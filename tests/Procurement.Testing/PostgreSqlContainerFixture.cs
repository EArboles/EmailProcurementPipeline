using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Procurement.Data;
using Testcontainers.PostgreSql;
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
    /// Синхронизирует ленивый запуск контейнера и применение миграций:
    /// гарантирует единственный старт при конкурентных обращениях из тестов.
    /// </summary>
    private readonly SemaphoreSlim _startLock = new(1, 1);

    /// <summary>
    /// Кэшированная строка подключения; <c>null</c>, пока контейнер не запущен.
    /// </summary>
    private volatile string? _connectionString;

    /// <summary>
    /// Признак запущенного контейнера: выставляется сразу после <c>StartAsync</c>,
    /// чтобы <see cref="DisposeAsync"/> не обращался к Docker, если контейнер не стартовал
    /// (например, при юнит-прогоне), но гарантированно освобождал запущенный контейнер.
    /// </summary>
    private volatile bool _started;

    /// <summary>
    /// Строка подключения к запущенному контейнеру PostgreSQL.
    /// При первом обращении контейнер запускается и применяются миграции EF Core.
    /// </summary>
    public string ConnectionString => GetConnectionString();

    /// <summary>
    /// Фикстура не запускает контейнер при инициализации коллекции: xUnit создаёт фикстуру
    /// даже для прогона, где БД не используется, поэтому старт вынесен в ленивую инициализацию.
    /// </summary>
    /// <returns>Завершённая задача.</returns>
    public Task InitializeAsync() => Task.CompletedTask;

    /// <summary>
    /// Возвращает строку подключения, при необходимости запуская контейнер и применяя миграции
    /// <see cref="ProcurementDbContext"/>, чтобы тесты работали с той же схемой, что и развёрнутая
    /// система (ТЗ §8).
    /// </summary>
    /// <returns>Строка подключения к тестовой БД.</returns>
    public string GetConnectionString()
    {
        string? connectionString = _connectionString;

        if (connectionString is not null)
            return connectionString;

        // В тестах xUnit SynchronizationContext отсутствует (тесты выполняются в пуле потоков),
        // поэтому синхронное ожидание безопасно и не приводит к deadlock.
        return EnsureStartedAsync().GetAwaiter().GetResult();
    }

    /// <summary>
    /// Асинхронно и однократно запускает контейнер PostgreSQL и применяет миграции.
    /// </summary>
    /// <returns>Строка подключения к тестовой БД.</returns>
    private async Task<string> EnsureStartedAsync()
    {
        string? connectionString = _connectionString;

        if (connectionString is not null)
            return connectionString;

        await _startLock.WaitAsync().ConfigureAwait(false);

        try
        {
            if (_connectionString is not null)
                return _connectionString;

            await _container.StartAsync().ConfigureAwait(false);
            _started = true;

            DbContextOptions<ProcurementDbContext> options = new DbContextOptionsBuilder<ProcurementDbContext>()
                .UseNpgsql(_container.GetConnectionString())
                .Options;

            await using ProcurementDbContext dbContext = new(options);
            await dbContext.Database.MigrateAsync().ConfigureAwait(false);

            _connectionString = _container.GetConnectionString();
            return _connectionString;
        }
        finally
        {
            _startLock.Release();
        }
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
    /// При первом вызове запускает контейнер PostgreSQL и применяет миграции.
    /// </summary>
    /// <returns>Задача, завершающаяся после очистки.</returns>
    public async Task ResetDatabaseAsync()
    {
        await EnsureStartedAsync().ConfigureAwait(false);

        await using ProcurementDbContext dbContext = CreateDbContext();

        await dbContext.Database.ExecuteSqlRawAsync(
            "TRUNCATE TABLE attachments, reports, procurements, emails RESTART IDENTITY CASCADE");
    }

    /// <summary>
    /// Останавливает и удаляет контейнер PostgreSQL, если он был запущен.
    /// </summary>
    /// <returns>Задача, завершающаяся после остановки контейнера.</returns>
    public async Task DisposeAsync()
    {
        // Контейнер не стартовал (например, при юнит-прогоне) — обращаться к Docker не нужно.
        if (!_started)
            return;

        await _container.DisposeAsync().ConfigureAwait(false);
    }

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
