using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Procurement.Api.Contracts;
using Procurement.Api.Services;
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

    /// <summary>Имя контрагента, подавшего предложение по закупке-переторжке.</summary>
    public const string SecondContractorName = "ООО Лютик";

    /// <summary>Имя тестовой DLQ-очереди.</summary>
    public const string DlqQueueName = "email-received_error";

    /// <summary>Идентификатор первого тестового сообщения DLQ.</summary>
    public static readonly Guid DlqMessageId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    /// <summary>Идентификатор второго тестового сообщения DLQ.</summary>
    public static readonly Guid SecondDlqMessageId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    /// <summary>Идентификатор сообщения, которого нет в DLQ (для проверки 404).</summary>
    public static readonly Guid UnknownDlqMessageId = Guid.Parse("33333333-3333-3333-3333-333333333333");

    /// <summary>Идентификатор тестового письма со статусом <c>Failed</c>.</summary>
    public static readonly Guid FailedEmailMessageId = Guid.Parse("44444444-4444-4444-4444-444444444444");

    /// <summary>Идентификатор тестового успешно обработанного письма.</summary>
    public static readonly Guid ProcessedEmailMessageId = Guid.Parse("55555555-5555-5555-5555-555555555555");

    /// <summary>Фейковый клиент DLQ, подменяющий RabbitMQ Management API в тестах.</summary>
    public FakeDlqClient DlqClient { get; } = CreateDlqClient();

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

            // DLQ-клиент подменяется фейком: интеграционные тесты не обращаются к RabbitMQ Management API.
            services.RemoveAll<IDlqClient>();
            services.AddSingleton<IDlqClient>(DlqClient);
        });
    }

    /// <summary>
    /// Создаёт фейковый DLQ-клиент с двумя тестовыми сообщениями.
    /// </summary>
    /// <returns>Фейковый клиент DLQ.</returns>
    private static FakeDlqClient CreateDlqClient()
    {
        FakeDlqClient client = new();

        client.Add(new DlqMessageDto
        {
            MessageId = DlqMessageId.ToString(),
            QueueName = DlqQueueName,
            MessageType = "urn:message:Procurement.Shared.Messages:EmailReceived",
            Reason = "PDF-документ недействителен",
            SentTime = DateTime.UtcNow.AddHours(-1),
            DeliveryCount = 3,
            Payload = "{\"messageId\":\"" + DlqMessageId + "\"}"
        });

        client.Add(new DlqMessageDto
        {
            MessageId = SecondDlqMessageId.ToString(),
            QueueName = "auto-reply-required_error",
            MessageType = "urn:message:Procurement.Shared.Messages:AutoReplyRequired",
            Reason = "Ошибка сохранения",
            SentTime = DateTime.UtcNow.AddHours(-3),
            DeliveryCount = 5,
            Payload = "{\"messageId\":\"" + SecondDlqMessageId + "\"}"
        });

        return client;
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

            // Письма для проверки GET /api/emails?status=Failed (ТЗ §10).
            dbContext.Emails.AddRange(
                new EmailEntity
                {
                    MessageId = FailedEmailMessageId,
                    FromAddress = "contractor@unknown-domain.local",
                    Subject = "Отклик по неизвестной закупке",
                    Status = EmailStatus.Failed,
                    Classification = EmailClassification.Error,
                    ReceivedAt = DateTime.UtcNow.AddHours(-6),
                    ProcessedAt = DateTime.UtcNow.AddHours(-6)
                },
                new EmailEntity
                {
                    MessageId = ProcessedEmailMessageId,
                    FromAddress = "contractor@romashka.local",
                    Subject = "Коммерческое предложение",
                    Status = EmailStatus.Processed,
                    Classification = EmailClassification.Proposal,
                    ReceivedAt = DateTime.UtcNow.AddHours(-4),
                    ProcessedAt = DateTime.UtcNow.AddHours(-4)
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
                },
                new AttachmentEntity
                {
                    MessageId = Guid.NewGuid(),
                    ProcurementId = rebooking.Id,
                    Contractor = SecondContractorName,
                    FileName = "rebooking-proposal.pdf",
                    StoragePath = $@"2024\{RebookingNumber}\{SecondContractorName}\rebooking-proposal.pdf",
                    SavedAt = DateTime.UtcNow.AddHours(-4)
                });

            dbContext.SaveChanges();

            _seeded = true;
        }
    }
}
