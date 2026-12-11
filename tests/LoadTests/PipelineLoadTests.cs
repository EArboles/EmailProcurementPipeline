using System.Diagnostics;
using System.Globalization;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Procurement.Data;
using Procurement.Data.Entities;
using Procurement.Shared.Interfaces;
using Procurement.Shared.Messages;
using Procurement.Testing;
using Storage.Worker.Consumers;
using Storage.Worker.Configuration;
using Storage.Worker.Services;
using Xunit.Abstractions;

namespace LoadTests;

/// <summary>
/// Нагрузочный тест сквозного сценария «эмулятор почты → Storage.Worker».
/// Проверяет, что 500 писем всех типов (объявление, два отклика, робот, «КИМ») обрабатываются
/// консьюмером <see cref="EmailReceivedConsumer"/> без ошибок, а виртуальное время
/// (<see cref="FakeTimeProvider"/>) позволяет «растянуть» нагрузку на 10 дней.
/// RabbitMQ не используется: консьюмер вызывается напрямую через DI, БД — EF Core InMemory,
/// файловое хранилище — реальный <see cref="FileStorageService"/> во временном каталоге.
/// </summary>
public sealed class PipelineLoadTests : IDisposable
{
    /// <summary>
    /// Общее количество писем в нагрузочном сценарии.
    /// </summary>
    private const int TotalEmails = 500;

    /// <summary>
    /// Сколько писем «приходит» в один виртуальный день.
    /// </summary>
    private const int EmailsPerDay = 50;

    /// <summary>
    /// Количество виртуальных дней: 500 писем / 50 писем в день.
    /// </summary>
    private const int Days = TotalEmails / EmailsPerDay;

    /// <summary>
    /// Размер шаблонного цикла эмулятора (объявление, два отклика, робот, «КИМ»).
    /// </summary>
    private const int TemplateCycleSize = Ingestion.Worker.EmulatorMailSource.DefaultMessageCount;

    /// <summary>
    /// Сколько писем-роботов генерируется за один цикл (они игнорируются по ТЗ §3.1.3).
    /// </summary>
    private const int AutoReplyEmailsPerCycle = 1;

    /// <summary>
    /// Количество писем-роботов во всём сценарии.
    /// </summary>
    private const int AutoReplyEmails = TotalEmails / TemplateCycleSize * AutoReplyEmailsPerCycle;

    /// <summary>
    /// Номер закупки, извлекаемый из темы писем эмулятора и из PDF-объявления.
    /// </summary>
    private const string ProcurementNumber = "ЗК-2026-00123";

    /// <summary>
    /// Ответственный, извлекаемый из PDF-объявления эмулятора.
    /// </summary>
    private const string ExpectedResponsible = "Иванов И.И.";

    /// <summary>
    /// Срок подачи заявок из PDF-объявления эмулятора: позже всех виртуальных дат теста,
    /// поэтому отклики принимаются, а автоответы не публикуются.
    /// </summary>
    private static readonly DateOnly ExpectedDeadline = new(2026, 12, 12);

    /// <summary>
    /// Начало виртуального времени теста (UTC).
    /// </summary>
    private static readonly DateTimeOffset StartTime = new(2026, 3, 2, 8, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// Предельное время выполнения сценария: защита от деградации производительности.
    /// </summary>
    private static readonly TimeSpan MaxElapsed = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Имя InMemory-базы данных: уникально для каждого запуска теста.
    /// </summary>
    private readonly string _databaseName = $"LoadTests_{Guid.NewGuid():N}";

    /// <summary>
    /// Вывод результатов теста (время выполнения, пропускная способность).
    /// </summary>
    private readonly ITestOutputHelper _output;

    /// <summary>
    /// Виртуальное время теста: сдвигается между днями, влияет на метки писем и дедлайн закупки.
    /// </summary>
    private readonly FakeTimeProvider _timeProvider = new(StartTime);

    /// <summary>
    /// Временный каталог файлового хранилища, удаляемый после теста.
    /// </summary>
    private readonly TemporaryDirectory _storageRoot = new("ProcurementLoadTests");

    /// <summary>
    /// Мок публикации событий: RabbitMQ не используется, но вызовы фиксируются.
    /// </summary>
    private readonly Mock<IPublishEndpoint> _publishEndpointMock = new();

    /// <summary>
    /// DI-контейнер со всеми реальными сервисами Storage.Worker.
    /// </summary>
    private readonly ServiceProvider _serviceProvider;

    /// <summary>
    /// Создаёт DI-контейнер нагрузочного теста.
    /// </summary>
    /// <param name="output">Вывод теста (xUnit).</param>
    public PipelineLoadTests(ITestOutputHelper output)
    {
        _output = output;

        _publishEndpointMock
            .Setup(endpoint => endpoint.Publish(It.IsAny<AutoReplyRequired>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        ServiceCollection services = new();
        ConfigureServices(services);
        _serviceProvider = services.BuildServiceProvider();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _serviceProvider.Dispose();
        _storageRoot.Dispose();
    }

    /// <summary>
    /// Регистрирует сервисы Storage.Worker так же, как <c>Program.cs</c>, но без MassTransit/RabbitMQ:
    /// EF Core InMemory вместо PostgreSQL, мок <see cref="IPublishEndpoint"/>, эмулятор маршрутизатора.
    /// Консьюмер <see cref="EmailReceivedConsumer"/> резолвится из контейнера — это и есть проверка DI-графа.
    /// </summary>
    /// <param name="services">Коллекция сервисов.</param>
    private void ConfigureServices(IServiceCollection services)
    {
        // Логи не нужны в нагрузочном прогоне: минимальный уровень Warning и без провайдеров вывода.
        services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.Warning));

        // Виртуальное время: используется консьюмером, файловым хранилищем и эмулятором источника.
        services.AddSingleton<TimeProvider>(_timeProvider);

        services.AddDbContext<ProcurementDbContext>(options => options.UseInMemoryDatabase(_databaseName));

        services.AddSingleton(Options.Create(CreateMailSettings()));
        services.AddSingleton(Options.Create(CreateProcurementSettings()));
        services.AddSingleton(Options.Create(CreateRoutingSettings()));
        services.AddSingleton(Options.Create(CreatePdfParsingSettings()));
        services.AddSingleton(Options.Create(new StorageSettings { RootPath = _storageRoot.Path }));

        services.AddSingleton(_publishEndpointMock.Object);

        services.AddScoped<IFileStorageService, FileStorageService>();
        services.AddScoped<IPdfParserService, PdfParserService>();
        services.AddScoped<IMailRouter, Storage.Worker.EmulatorMailRouter>();
        services.AddScoped<EmailReceivedConsumer>();
    }

    /// <summary>
    /// Настройки почты из <c>appsettings.json</c> Storage.Worker.
    /// </summary>
    /// <returns>Настройки почты для консьюмера.</returns>
    private static MailSettings CreateMailSettings() => new()
    {
        HomeDomain = "home-domain.local",
        AutoReplyHeaderNames = ["Auto-Submitted", "X-Autoreply", "X-Auto-Response-Suppress"],
        ProcessedHomeDomainFolder = "Обработано (Домашний домен)",
        ProcessedContractorsFolder = "Обработано (Контрагенты)",
        OtherFolder = "Прочее",
        ErrorsHomeDomainFolder = "Ошибки (Домашний домен)",
        ErrorsContractorsFolder = "Ошибки (Контрагенты)"
    };

    /// <summary>
    /// Настройки обработки закупок из <c>appsettings.json</c> Storage.Worker.
    /// </summary>
    /// <returns>Настройки с regex номера и источниками номера закупки.</returns>
    private static ProcurementSettings CreateProcurementSettings() => new()
    {
        NumberRegex = @"\b[А-ЯA-Z]{2,4}-\d{4}-\d{3,6}\b",
        NumberSources = ["Subject", "Pdf"],
        RebookingKeyword = "Переторжка"
    };

    /// <summary>
    /// Инструкции по маршрутизации из <c>appsettings.json</c> Storage.Worker
    /// (письма «КИМ» игнорируются и перемещаются в отдельную папку, ТЗ §3.2.4).
    /// </summary>
    /// <returns>Настройки маршрутизации.</returns>
    private static RoutingSettings CreateRoutingSettings() => new()
    {
        Instructions =
        [
            new RoutingInstruction
            {
                Name = "КИМ",
                MatchField = "Both",
                MatchText = "КИМ",
                Action = "MoveToFolder",
                Folder = "КИМ"
            },
            new RoutingInstruction
            {
                Name = "Архив",
                MatchField = "Subject",
                MatchText = "[АРХИВ]",
                Action = "MoveToFolder",
                Folder = "Архив"
            }
        ]
    };

    /// <summary>
    /// Настройки парсинга PDF из <c>appsettings.json</c> Storage.Worker.
    /// Парсер реальный, поэтому PDF-объявление эмулятора проходит production-путь извлечения данных.
    /// </summary>
    /// <returns>Настройки с шаблоном извлечения номера, ответственного и срока.</returns>
    private static PdfParsingSettings CreatePdfParsingSettings() => new()
    {
        Templates =
        [
            new PdfParsingTemplate
            {
                Name = "Default",
                Fields = new Dictionary<string, PdfFieldPattern>
                {
                    ["Number"] = new() { Regex = @"№\s*закупки[:\s]*(?<value>[\w-]+)" },
                    ["Responsible"] = new()
                    {
                        Regex = @"Ответственн\w+[:\s]*(?<value>[А-ЯЁ][а-яё]+\s+[А-ЯЁ]\.\s*[А-ЯЁ]\.)"
                    },
                    ["Deadline"] = new() { Regex = @"Срок\s+подачи[:\s]*(?<value>\d{2}\.\d{2}\.\d{4})" }
                }
            }
        ],
        RebookingKeyword = "Переторжка",
        // Стратегия Dlq, как в production: если PDF перестанет парситься, тест обязан упасть,
        // а не тихо записать письма в «Прочее».
        FallbackOnNoMatch = "Dlq"
    };

    /// <summary>
    /// Создаёт мок <see cref="ConsumeContext{T}"/> для переданного сообщения.
    /// Шина не используется: консьюмер вызывается напрямую, как в юнит-тестах Storage.Worker.
    /// </summary>
    /// <typeparam name="T">Тип сообщения.</typeparam>
    /// <param name="message">Сообщение, которое вернёт <c>context.Message</c>.</param>
    /// <returns>Настроенный мок контекста MassTransit.</returns>
    private static Mock<ConsumeContext<T>> CreateConsumeContext<T>(T message)
        where T : class
    {
        Mock<ConsumeContext<T>> contextMock = new();
        contextMock.SetupGet(context => context.Message).Returns(message);
        contextMock.SetupGet(context => context.CancellationToken).Returns(CancellationToken.None);
        return contextMock;
    }

    /// <summary>
    /// Нагрузочный сценарий: 500 писем (10 виртуальных дней по 50 писем) проходят через
    /// <see cref="EmailReceivedConsumer"/> без единой ошибки. Проверяется, что виртуальное время
    /// сдвигается день за днём, письма-роботы игнорируются (ТЗ §3.1.3), а остальные типы писем
    /// доходят до БД; время выполнения ограничено разумным пределом.
    /// </summary>
    [Fact]
    public async Task Consume_500EmailsOverTenVirtualDays_AllEmailsProcessedWithoutErrors()
    {
        // Arrange: 500 писем = 10 полных дней по 50 писем (10 шаблонных циклов в день).
        Assert.Equal(0, TotalEmails % TemplateCycleSize);
        Assert.Equal(0, EmailsPerDay % TemplateCycleSize);

        Ingestion.Worker.EmulatorMailSource source = new(_timeProvider, TimeSpan.Zero, TotalEmails);

        int processedCount = 0;
        List<DateTime> virtualDays = [];
        Stopwatch stopwatch = Stopwatch.StartNew();

        await using IAsyncEnumerator<EmailReceived> enumerator =
            source.ReadAsync(CancellationToken.None).GetAsyncEnumerator();

        for (int day = 0; day < Days; day++)
        {
            // Каждый новый день сдвигает виртуальные часы на сутки.
            if (day > 0)
                _timeProvider.Advance(TimeSpan.FromDays(1));

            DateTime dayStart = _timeProvider.GetUtcNow().UtcDateTime;
            virtualDays.Add(dayStart);

            for (int index = 0; index < EmailsPerDay; index++)
            {
                Assert.True(
                    await enumerator.MoveNextAsync(),
                    $"Источник должен отдать {TotalEmails} писем, но поток закончился на {processedCount + 1}-м письме.");

                EmailReceived message = enumerator.Current;

                // Метка письма соответствует текущему виртуальному дню: время сдвигается корректно.
                Assert.Equal(dayStart.Date, message.ReceivedAt.Date);

                // Обработка через DI: новый scope на письмо — как у MassTransit на одно сообщение.
                using IServiceScope scope = _serviceProvider.CreateScope();
                EmailReceivedConsumer consumer = scope.ServiceProvider.GetRequiredService<EmailReceivedConsumer>();
                await consumer.Consume(CreateConsumeContext(message).Object);

                processedCount++;
            }
        }

        stopwatch.Stop();

        // Assert: поток исчерпан ровно на 500 письмах и ни одно письмо не привело к исключению.
        Assert.False(await enumerator.MoveNextAsync());
        Assert.Equal(TotalEmails, processedCount);
        Assert.Equal(Days, virtualDays.Distinct().Count());

        // Assert: состояние InMemory-БД проверяется отдельным контекстом (данные общие для DI-графа).
        await using AsyncServiceScope assertScope = _serviceProvider.CreateAsyncScope();
        ProcurementDbContext dbContext = assertScope.ServiceProvider.GetRequiredService<ProcurementDbContext>();

        int emailRecords = await dbContext.Emails.CountAsync();
        int announcementRecords = await dbContext.Emails
            .CountAsync(email => email.Classification == EmailClassification.Announcement);
        int proposalRecords = await dbContext.Emails
            .CountAsync(email => email.Classification == EmailClassification.Proposal);
        int instructionRecords = await dbContext.Emails
            .CountAsync(email => email.Classification == EmailClassification.Instruction);
        int processedEmails = await dbContext.Emails.CountAsync(email => email.Status == EmailStatus.Processed);
        int ignoredEmails = await dbContext.Emails.CountAsync(email => email.Status == EmailStatus.Ignored);
        int failedEmails = await dbContext.Emails.CountAsync(email => email.Status == EmailStatus.Failed);
        int otherRecords = await dbContext.Emails.CountAsync(email => email.Classification == EmailClassification.Other);
        int errorRecords = await dbContext.Emails.CountAsync(email => email.Classification == EmailClassification.Error);
        int distinctMessageIds = await dbContext.Emails.Select(email => email.MessageId).Distinct().CountAsync();
        int attachmentRecords = await dbContext.Attachments.CountAsync();
        List<ProcurementEntity> procurements = await dbContext.Procurements.ToListAsync();
        List<DateTime> receivedAtValues = await dbContext.Emails.Select(email => email.ReceivedAt).ToListAsync();

        int cycles = TotalEmails / TemplateCycleSize;
        // Роботы не сохраняются вообще (ТЗ §3.1.3), остальные письма дают по одной записи.
        int expectedEmailRecords = TotalEmails - AutoReplyEmails;

        Assert.Equal(expectedEmailRecords, emailRecords);
        Assert.Equal(cycles, announcementRecords);
        Assert.Equal(cycles * 2, proposalRecords);
        Assert.Equal(cycles, instructionRecords);
        Assert.Equal(announcementRecords + proposalRecords, processedEmails);
        Assert.Equal(instructionRecords, ignoredEmails);
        Assert.Equal(0, failedEmails);
        Assert.Equal(0, otherRecords);
        Assert.Equal(0, errorRecords);
        Assert.Equal(emailRecords, distinctMessageIds);
        Assert.Equal(announcementRecords + proposalRecords, attachmentRecords);

        // Все письма обработаны в пределах десяти виртуальных дней (метки не «схлопнулись»).
        Assert.Equal(Days, receivedAtValues.Select(value => value.Date).Distinct().Count());

        // Переторжки нет: 100 объявлений с одним номером обновили одну запись закупки (ТЗ §7.1).
        ProcurementEntity procurement = Assert.Single(procurements);
        Assert.Equal(ProcurementNumber, procurement.Number);
        Assert.Equal(ExpectedResponsible, procurement.Responsible);
        Assert.Equal(ExpectedDeadline, procurement.Deadline);

        // Ни одного отказа (закупка не найдена / срок истёк) — значит, автоответы не публиковались.
        _publishEndpointMock.Verify(
            endpoint => endpoint.Publish(It.IsAny<AutoReplyRequired>(), It.IsAny<CancellationToken>()),
            Times.Never);

        // Assert: производительность в разумных пределах + диагностика в выводе теста.
        double seconds = stopwatch.Elapsed.TotalSeconds;
        _output.WriteLine($"Обработано писем: {processedCount} за {Days} виртуальных дней.");
        _output.WriteLine($"Записей о письмах в БД: {emailRecords} (роботов проигнорировано: {AutoReplyEmails}).");
        _output.WriteLine($"Вложений: {attachmentRecords}, закупок: {procurements.Count}.");
        _output.WriteLine(string.Format(
            CultureInfo.InvariantCulture,
            "Время выполнения: {0:F2} с ({1:F1} писем/с).",
            seconds,
            seconds > 0 ? TotalEmails / seconds : 0));

        Assert.True(
            stopwatch.Elapsed < MaxElapsed,
            string.Format(
                CultureInfo.InvariantCulture,
                "Обработка {0} писем заняла {1:F2} с, что превышает предельные {2:F0} с.",
                TotalEmails,
                seconds,
                MaxElapsed.TotalSeconds));
    }
}
