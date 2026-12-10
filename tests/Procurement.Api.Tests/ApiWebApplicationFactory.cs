using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Procurement.Data;
using Procurement.Data.Entities;

namespace Procurement.Api.Tests;

/// <summary>
/// Фабрика тестового хоста <c>Procurement.Api</c> для интеграционных тестов:
/// подменяет PostgreSQL на InMemory-провайдер, отключает RabbitMQ (пустой
/// <c>RabbitMq:Host</c> включает in-memory транспорт MassTransit, брокер не нужен)
/// и заполняет БД тестовыми данными.
/// </summary>
public sealed class ApiWebApplicationFactory : WebApplicationFactory<Program>
{
    /// <summary>Номер тестовой закупки с кириллицей (проверяется маршрутизация URL).</summary>
    public const string ProcurementNumber = "ЗК-2024-00123";

    /// <summary>Номер тестовой закупки-переторжки.</summary>
    public const string RebookingNumber = "ЗК-2024-00456";

    /// <summary>Номер закупки, которой нет в БД (для проверки 404).</summary>
    public const string UnknownNumber = "ЗК-2024-99999";

    /// <summary>Имя контрагента, подавшего предложение по первой закупке.</summary>
    public const string ContractorName = "ООО Ромашка";

    /// <summary>Уникальное имя InMemory-базы данных теста.</summary>
    private readonly string _databaseName = $"ProcurementApiTests_{Guid.NewGuid():N}";

    /// <summary>Синхронизирует однократное заполнение БД.</summary>
    private readonly object _seedLock = new();

    /// <summary>Признак заполненной тестовой БД.</summary>
    private bool _seeded;

    /// <inheritdoc />
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");

        // Пустой хост → in-memory транспорт MassTransit: брокер в тестах не требуется.
        builder.UseSetting("RabbitMq:Host", string.Empty);
        builder.UseSetting("ConnectionStrings:DefaultConnection", "Host=localhost;Port=5432;Database=api-tests");

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<DbContextOptions>();
            services.RemoveAll<DbContextOptions<ProcurementDbContext>>();
            services.RemoveAll<ProcurementDbContext>();

            services.AddDbContext<ProcurementDbContext>(options => options.UseInMemoryDatabase(_databaseName));
        });
    }

    /// <summary>
    /// Создаёт HTTP-клиент тестового хоста и однократно заполняет тестовую БД.
    /// </summary>
    /// <remarks>
    /// Заполнение выполняется после создания клиента, то есть после того, как хост собран
    /// и <see cref="ConfigureWebHost"/> заменил регистрацию контекста БД на InMemory-провайдер.
    /// </remarks>
    /// <returns>HTTP-клиент тестового хоста.</returns>
    public HttpClient CreateSeededClient()
    {
        HttpClient client = CreateClient();
        EnsureSeeded();

        return client;
    }

    /// <summary>
    /// Заполняет тестовую БД один раз за время жизни фабрики.
    /// </summary>
    private void EnsureSeeded()
    {
        if (_seeded)
            return;

        lock (_seedLock)
        {
            if (_seeded)
                return;

            using IServiceScope scope = Services.CreateScope();
            ProcurementDbContext dbContext = scope.ServiceProvider.GetRequiredService<ProcurementDbContext>();

            ProcurementEntity primary = new()
            {
                Number = ProcurementNumber,
                Type = "Primary",
                Responsible = "Иванов И.И.",
                Deadline = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-2)),
                State = "Reported",
                CreatedAt = DateTime.UtcNow.AddDays(-10),
                UpdatedAt = DateTime.UtcNow.AddHours(-2)
            };

            ProcurementEntity rebooking = new()
            {
                Number = RebookingNumber,
                Type = "Rebooking",
                Responsible = "Петров П.П.",
                Deadline = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(3)),
                State = "Open",
                CreatedAt = DateTime.UtcNow.AddDays(-1),
                UpdatedAt = DateTime.UtcNow.AddHours(-1)
            };

            dbContext.Procurements.AddRange(primary, rebooking);

            dbContext.Reports.Add(new ReportEntity
            {
                ProcurementNumber = ProcurementNumber,
                ReportPath = $@"2024\{ProcurementNumber}\report.pdf",
                GeneratedAt = DateTime.UtcNow.AddHours(-2)
            });

            dbContext.Attachments.AddRange(
                new AttachmentEntity
                {
                    MessageId = Guid.NewGuid(),
                    ProcurementId = primary.Id,
                    Contractor = null,
                    FileName = "documentation.pdf",
                    StoragePath = $@"2024\{ProcurementNumber}\documentation.pdf",
                    SavedAt = DateTime.UtcNow.AddDays(-9)
                },
                new AttachmentEntity
                {
                    MessageId = Guid.NewGuid(),
                    ProcurementId = primary.Id,
                    Contractor = ContractorName,
                    FileName = "proposal.pdf",
                    StoragePath = $@"2024\{ProcurementNumber}\{ContractorName}\proposal.pdf",
                    SavedAt = DateTime.UtcNow.AddDays(-5)
                });

            dbContext.SaveChanges();

            _seeded = true;
        }
    }
}
