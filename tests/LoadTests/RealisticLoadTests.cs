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
using Procurement.Shared.Models;
using Procurement.Testing;
using Storage.Worker.Consumers;
using Storage.Worker.Configuration;
using Storage.Worker.Services;
using Xunit.Abstractions;

namespace LoadTests;

/// <summary>
/// Нагрузочный тест с разнообразием данных (второй сценарий после <see cref="PipelineLoadTests"/>).
/// Генерирует 200 писем по дереву решений с вероятностями 80/20 и 70/30: объявления закупок,
/// отклики контрагентов, вопросы без вложений и ответы домашнего домена. Данные берутся из пулов
/// (10 номеров закупок, 20 контрагентов, 5 дедлайнов, 5 шаблонов вопросов), генератор детерминирован
/// фиксированным сидом <c>new Random(42)</c>.
/// Проверяются разнообразие записей в БД, баланс вложений («отклики + объявления»), наличие писем
/// статусов <see cref="EmailStatus.Failed"/> и <see cref="EmailStatus.Processed"/>, а также защиты от
/// «мёртвых» веток: первое письмо сценария всегда становится объявлением закупки.
/// RabbitMQ не используется: консьюмер вызывается напрямую через DI, БД — EF Core InMemory,
/// файловое хранилище — реальный <see cref="FileStorageService"/> во временном каталоге,
/// PDF — реальный <see cref="PdfParserService"/>, поэтому объявления проходят production-путь.
/// Все проверки выполняются после прогона: сначала собирается статистика (и список исключений),
/// затем выводится диагностика, и только потом проверяются утверждения.
/// </summary>
public sealed class RealisticLoadTests : IDisposable
{
    /// <summary>
    /// Общее количество писем в реалистичном сценарии.
    /// </summary>
    private const int TotalEmails = 200;

    /// <summary>
    /// Домашний домен закупщика (совпадает с <c>Mail:HomeDomain</c> в appsettings Storage.Worker).
    /// </summary>
    private const string HomeDomain = "home-domain.local";

    /// <summary>
    /// Адрес отправителя писем домашнего домена.
    /// </summary>
    private const string HomeAddress = "procurement@home-domain.local";

    /// <summary>
    /// Ответственный за закупку, извлекаемый из PDF-объявления (обязательное поле парсера).
    /// </summary>
    private const string Responsible = "Иванов И.И.";

    /// <summary>
    /// Вероятность того, что письмо пришло от контрагента (ТЗ §3.2.2), в процентах.
    /// </summary>
    private const int ContractorPercent = 80;

    /// <summary>
    /// Вероятность того, что письмо контрагента — отклик на существующую закупку, в процентах.
    /// </summary>
    private const int ProposalPercent = 70;

    /// <summary>
    /// Вероятность того, что письмо домашнего домена — объявление закупки, в процентах.
    /// </summary>
    private const int AnnouncementPercent = 70;

    /// <summary>
    /// Пул уникальных номеров закупок: больше десяти записей закупок в БД появиться не может.
    /// </summary>
    private static readonly string[] ProcurementNumbers =
        [.. Enumerable.Range(1, 10).Select(index => $"ЗК-2026-{index:D5}")];

    /// <summary>
    /// Пул контрагентов: название для тела письма и домен, который Storage.Worker использует как папку.
    /// </summary>
    private static readonly (string Name, string Domain)[] Contractors =
    [
        ("ООО «Ромашка»", "romashka.ru"),
        ("ПАО «Лука»", "luka.ru"),
        ("ИП Иванов", "ivanov-tender.ru"),
        ("ООО «СтройМонтаж»", "stroymontazh.ru"),
        ("АО «ТехноСервис»", "technoservice.ru"),
        ("ООО «ГазСнаб»", "gazsnab.ru"),
        ("ПАО «ЭнергоСеть»", "energoset.ru"),
        ("ООО «МеталлТорг»", "metalltorg.ru"),
        ("ИП Петрова", "petrova-supply.ru"),
        ("ООО «ЛогистикПро»", "logisticspro.ru"),
        ("АО «НефтеХим»", "neftehim.ru"),
        ("ООО «СпецТехника»", "spectehnika.ru"),
        ("ЗАО «МедСервис»", "medservice.ru"),
        ("ООО «ТрансЛогистика»", "translogistika.ru"),
        ("ПАО «СтройИнвест»", "stroyinvest.ru"),
        ("ООО «КомплектСнаб»", "komplektsnab.ru"),
        ("ИП Смирнов", "smirnov-biz.ru"),
        ("ООО «ПромОборудование»", "promoborudovanie.ru"),
        ("АО «ЭлектроМонтаж»", "electromontazh.ru"),
        ("ООО «ХимПром»", "himprom.ru")
    ];

    /// <summary>
    /// Пул дедлайнов: два в прошлом (отклики на такие закупки станут <see cref="EmailStatus.Failed"/>)
    /// и три в будущем (отклики принимаются).
    /// </summary>
    private static readonly DateOnly[] Deadlines =
    [
        new(2026, 2, 20),
        new(2026, 3, 1),
        new(2026, 3, 10),
        new(2026, 3, 20),
        new(2026, 4, 1)
    ];

    /// <summary>
    /// Пул шаблонов вопросов контрагентов: письма без вложений — кандидаты в «Прочее» (ТЗ §7.3).
    /// </summary>
    private static readonly string[] QuestionTemplates =
    [
        "Просим уточнить требования к срокам поставки.",
        "Возможна ли поставка аналогов с улучшенными характеристиками?",
        "Уточните, пожалуйста, объём поставки по лоту.",
        "Просим разъяснить порядок приёмки и оплаты.",
        "Есть ли ограничения по производителю товара?"
    ];

    /// <summary>
    /// Начало виртуального времени теста (UTC).
    /// </summary>
    private static readonly DateTimeOffset StartTime = new(2026, 3, 2, 8, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// Шаг виртуального времени между письмами: 30 минут.
    /// </summary>
    private static readonly TimeSpan IntervalBetweenEmails = TimeSpan.FromMinutes(30);

    /// <summary>
    /// Предельное время выполнения сценария: защита от деградации производительности.
    /// </summary>
    private static readonly TimeSpan MaxElapsed = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Кэш PDF-отклика контрагента: содержимое отклика не парсится, поэтому один документ
    /// переиспользуется всеми письмами (создаётся один раз за прогон).
    /// </summary>
    private static readonly Lazy<byte[]> CachedProposalPdf = new(() => PdfTestHelper.CreatePdf(
        "Коммерческое предложение",
        "Мы готовы выполнить работы по закупке.",
        "С уважением, отдел продаж"));

    /// <summary>
    /// Имя InMemory-базы данных: уникально для каждого запуска теста.
    /// </summary>
    private readonly string _databaseName = $"RealisticLoadTests_{Guid.NewGuid():N}";

    /// <summary>
    /// Вывод результатов теста: диагностика печатается до проверок, чтобы падение было информативным.
    /// </summary>
    private readonly ITestOutputHelper _output;

    /// <summary>
    /// Генератор случайных чисел с фиксированным сидом: сценарий детерминирован от запуска к запуску.
    /// </summary>
    private readonly Random _random = new(42);

    /// <summary>
    /// Виртуальное время теста: сдвигается между письмами, влияет на метки писем и проверку дедлайнов.
    /// </summary>
    private readonly FakeTimeProvider _timeProvider = new(StartTime);

    /// <summary>
    /// Временный каталог файлового хранилища, удаляемый после теста.
    /// </summary>
    private readonly TemporaryDirectory _storageRoot = new("ProcurementRealisticLoadTests");

    /// <summary>
    /// Мок публикации событий: RabbitMQ не используется, но вызовы <see cref="AutoReplyRequired"/> фиксируются.
    /// </summary>
    private readonly Mock<IPublishEndpoint> _publishEndpointMock = new();

    /// <summary>
    /// DI-контейнер со всеми реальными сервисами Storage.Worker.
    /// </summary>
    private readonly ServiceProvider _serviceProvider;

    /// <summary>
    /// Номера закупок, объявленных к текущему моменту генерации: пул для откликов и вопросов.
    /// </summary>
    private readonly List<string> _announced = [];

    /// <summary>
    /// Актуальные дедлайны объявленных закупок: повторное объявление перезаписывает срок (ТЗ §7.1),
    /// поэтому прогноз результата отклика совпадает с проверкой консьюмера.
    /// </summary>
    private readonly Dictionary<string, DateOnly> _procurementDeadlines = new(StringComparer.Ordinal);

    /// <summary>
    /// Кэш PDF-объявлений по паре «номер + дедлайн»: одинаковые документы генерируются один раз.
    /// </summary>
    private readonly Dictionary<(string Number, DateOnly Deadline), byte[]> _announcementPdfCache = [];

    /// <summary>
    /// Исключения, возникшие при обработке писем. Тест не прерывается, чтобы собрать полную картину;
    /// пустой список проверяется в конце.
    /// </summary>
    private readonly List<Exception> _processingErrors = [];

    /// <summary>
    /// Случайное стартовое смещение в пуле номеров закупок: объявления покрывают пул по кругу.
    /// </summary>
    private readonly int _numberOffset;

    /// <summary>
    /// Индекс следующего объявления в пуле номеров (с учётом <see cref="_numberOffset"/>).
    /// </summary>
    private int _nextNumberIndex;

    /// <summary>
    /// Количество писем-объявлений закупки.
    /// </summary>
    private int _announcements;

    /// <summary>
    /// Сколько объявлений закупки было создано первым письмом сценария
    /// (проверка защиты от «мёртвой» ветки: первое письмо не может остаться без закупки).
    /// </summary>
    private int _announcementsAfterFirstEmail;

    /// <summary>
    /// Количество откликов, принятых консьюмером (закупка существует и срок не истёк).
    /// </summary>
    private int _proposalSaved;

    /// <summary>
    /// Количество откликов, отклонённых из-за истёкшего срока (статус Failed).
    /// </summary>
    private int _proposalFailed;

    /// <summary>
    /// Количество вопросов контрагентов, сохранённых как «Прочее» (без вложений, срок не истёк).
    /// </summary>
    private int _questionOther;

    /// <summary>
    /// Количество вопросов контрагентов по просроченным закупкам (статус Failed).
    /// </summary>
    private int _questionFailed;

    /// <summary>
    /// Количество ответов домашнего домена на вопросы контрагентов
    /// (без номера — консьюмер классифицирует их как «Прочее»).
    /// </summary>
    private int _homeReplies;

    /// <summary>
    /// Количество писем, отправленных с домена контрагента (для проверки доли ≈ 80%).
    /// </summary>
    private int _contractorEmails;

    /// <summary>
    /// Количество вопросов контрагентов за весь сценарий (признак, что ветка вопросов «живая»).
    /// </summary>
    private int _questionsAsked;

    /// <summary>
    /// Сколько раз сработала защита «письмо контрагента при пустом пуле объявлений».
    /// </summary>
    private int _forcedNoAnnouncement;

    /// <summary>
    /// Сколько раз сработала защита «ответ на вопрос до первого вопроса контрагента».
    /// </summary>
    private int _forcedNoQuestions;

    /// <summary>
    /// Создаёт DI-контейнер реалистичного нагрузочного теста.
    /// </summary>
    /// <param name="output">Вывод теста (xUnit).</param>
    public RealisticLoadTests(ITestOutputHelper output)
    {
        _output = output;

        // Стартовое смещение берётся из сида: сценарий воспроизводим, но пул всегда обходится по кругу.
        _numberOffset = _random.Next(ProcurementNumbers.Length);

        _publishEndpointMock
            .Setup(endpoint => endpoint.Publish(It.IsAny<AutoReplyRequired>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // QuestPDF настраивается до первой генерации PDF (лицензия Community, встроенный шрифт с кириллицей).
        PdfTestHelper.EnsureConfigured();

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

        // Виртуальное время: используется консьюмером и файловым хранилищем (год и метки обработки).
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
        HomeDomain = HomeDomain,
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
    /// Инструкции по маршрутизации из <c>appsettings.json</c> Storage.Worker.
    /// Генерируемые письма не содержат этих литералов, поэтому инструкции не срабатывают:
    /// реальная конфигурация проверяется, но ветка игнорирования не «съедает» нагрузку.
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
    /// Парсер реальный, поэтому PDF-объявление проходит production-путь извлечения данных.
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
        // Стратегия Dlq, как в production: если объявление перестанет парситься, тест обязан упасть,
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
    /// Генерирует очередное письмо по дереву решений с вероятностями 80/20 и 70/30
    /// и обновляет статистику выбранной ветки (объявления, отклики, вопросы, ответы, защиты).
    /// </summary>
    /// <returns>Готовое событие <see cref="EmailReceived"/>.</returns>
    private EmailReceived GenerateEmail()
    {
        DateTime now = _timeProvider.GetUtcNow().UtcDateTime;
        bool isContractor = _random.Next(100) < ContractorPercent;

        // Защита от «мёртвой» ветки №1: отклик или вопрос не может ссылаться на несуществующую закупку.
        // Пока объявлений нет, письмо принудительно считается объявлением от домашнего домена.
        if (isContractor && _announced.Count == 0)
        {
            _forcedNoAnnouncement++;
            return CreateAnnouncement(now);
        }

        if (isContractor)
        {
            return _random.Next(100) < ProposalPercent
                ? CreateProposal(now)
                : CreateQuestion(now);
        }

        if (_random.Next(100) < AnnouncementPercent)
            return CreateAnnouncement(now);

        // Защита от «мёртвой» ветки №2: ответ на вопрос возможен, только если вопрос уже был.
        if (_questionsAsked > 0)
            return CreateHomeReply(now);

        _forcedNoQuestions++;
        return CreateAnnouncement(now);
    }

    /// <summary>
    /// Создаёт письмо-объявление закупки от домашнего домена (ТЗ §3.2.1): PDF с номером,
    /// ответственным и сроком. Номер берётся из пула по кругу, поэтому закупок не больше десяти.
    /// </summary>
    /// <param name="now">Текущее виртуальное время (UTC).</param>
    /// <returns>Готовое событие <see cref="EmailReceived"/>.</returns>
    private EmailReceived CreateAnnouncement(DateTime now)
    {
        string number = ProcurementNumbers[(_numberOffset + _nextNumberIndex) % ProcurementNumbers.Length];
        _nextNumberIndex++;

        DateOnly deadline = Deadlines[_random.Next(Deadlines.Length)];

        // Повторное объявление обновляет срок существующей закупки (ТЗ §7.1), а не создаёт новую.
        _procurementDeadlines[number] = deadline;

        if (!_announced.Contains(number, StringComparer.Ordinal))
            _announced.Add(number);

        byte[] pdf = GetAnnouncementPdf(number, deadline);
        Guid messageId = Guid.NewGuid();
        _announcements++;

        return new EmailReceived
        {
            MessageId = messageId,
            OccurredAt = now,
            CorrelationId = messageId.ToString(),
            From = HomeAddress,
            To = [HomeAddress],
            Subject = $"Объявление закупки {number}",
            Body = string.Format(
                CultureInfo.InvariantCulture,
                "Направляем документацию по закупке {0}. Срок подачи заявок: {1:dd.MM.yyyy}.",
                number,
                deadline),
            ReceivedAt = now,
            Headers = new() { { "Auto-Submitted", "no" } },
            Attachments =
            [
                new EmailAttachment
                {
                    Name = "documentation.pdf",
                    ContentType = "application/pdf",
                    SizeBytes = pdf.Length,
                    Content = pdf
                }
            ]
        };
    }

    /// <summary>
    /// Создаёт письмо-отклик контрагента на существующую закупку (ТЗ §3.2.2) с PDF-вложением.
    /// Если срок закупки на момент обработки уже истёк, консьюмер сохранит письмо со статусом
    /// <see cref="EmailStatus.Failed"/> — это учитывается в статистике ветки.
    /// </summary>
    /// <param name="now">Текущее виртуальное время (UTC).</param>
    /// <returns>Готовое событие <see cref="EmailReceived"/>.</returns>
    private EmailReceived CreateProposal(DateTime now)
    {
        string number = _announced[_random.Next(_announced.Count)];
        (string name, string domain) = Contractors[_random.Next(Contractors.Length)];

        if (IsDeadlineExpired(number, now))
            _proposalFailed++;
        else
            _proposalSaved++;

        byte[] pdf = CachedProposalPdf.Value;
        Guid messageId = Guid.NewGuid();
        _contractorEmails++;

        return new EmailReceived
        {
            MessageId = messageId,
            OccurredAt = now,
            CorrelationId = messageId.ToString(),
            From = $"manager@{domain}",
            To = [HomeAddress],
            Subject = $"Re: Предложение по закупке {number}",
            Body = $"{name}: направляем коммерческое предложение по закупке {number}.",
            ReceivedAt = now,
            Headers = new() { { "Auto-Submitted", "no" } },
            Attachments =
            [
                new EmailAttachment
                {
                    Name = "proposal.pdf",
                    ContentType = "application/pdf",
                    SizeBytes = pdf.Length,
                    Content = pdf
                }
            ]
        };
    }

    /// <summary>
    /// Создаёт письмо-вопрос контрагента без вложений — кандидат в «Прочее» (ТЗ §7.3).
    /// Если закупка уже просрочена, консьюмер отклонит письмо со статусом <see cref="EmailStatus.Failed"/>.
    /// </summary>
    /// <param name="now">Текущее виртуальное время (UTC).</param>
    /// <returns>Готовое событие <see cref="EmailReceived"/>.</returns>
    private EmailReceived CreateQuestion(DateTime now)
    {
        string number = _announced[_random.Next(_announced.Count)];
        (string name, string domain) = Contractors[_random.Next(Contractors.Length)];

        if (IsDeadlineExpired(number, now))
            _questionFailed++;
        else
            _questionOther++;

        _questionsAsked++;

        Guid messageId = Guid.NewGuid();
        _contractorEmails++;

        return new EmailReceived
        {
            MessageId = messageId,
            OccurredAt = now,
            CorrelationId = messageId.ToString(),
            From = $"manager@{domain}",
            To = [HomeAddress],
            Subject = $"Вопрос по закупке {number}",
            Body = $"{name}: {QuestionTemplates[_random.Next(QuestionTemplates.Length)]}",
            ReceivedAt = now,
            Headers = new() { { "Auto-Submitted", "no" } }
        };
    }

    /// <summary>
    /// Создаёт письмо домашнего домена — ответ на вопрос контрагента (без вложений).
    /// Номера закупки нет ни в теме, ни в теле, поэтому консьюмер классифицирует письмо
    /// как «Прочее» со статусом <see cref="EmailStatus.Processed"/> (ТЗ §7.3).
    /// </summary>
    /// <param name="now">Текущее виртуальное время (UTC).</param>
    /// <returns>Готовое событие <see cref="EmailReceived"/>.</returns>
    private EmailReceived CreateHomeReply(DateTime now)
    {
        Guid messageId = Guid.NewGuid();
        _homeReplies++;

        return new EmailReceived
        {
            MessageId = messageId,
            OccurredAt = now,
            CorrelationId = messageId.ToString(),
            From = HomeAddress,
            To = [HomeAddress],
            Subject = "Re: Вопрос по документации закупки",
            Body = "Отвечаем на вопрос контрагента: требования к поставке остаются без изменений.",
            ReceivedAt = now,
            Headers = new() { { "Auto-Submitted", "no" } }
        };
    }

    /// <summary>
    /// Проверяет, истёк ли срок подачи заявок по закупке на указанный момент времени.
    /// Логика повторяет проверку консьюмера: заявки после срока не принимаются (ТЗ §3.2.2).
    /// </summary>
    /// <param name="number">Номер закупки.</param>
    /// <param name="now">Текущее виртуальное время (UTC).</param>
    /// <returns><c>true</c>, если срок закупки уже в прошлом.</returns>
    private bool IsDeadlineExpired(string number, DateTime now) =>
        _procurementDeadlines.TryGetValue(number, out DateOnly deadline)
        && deadline < DateOnly.FromDateTime(now);

    /// <summary>
    /// Возвращает PDF-объявление закупки из кэша либо генерирует его.
    /// Ключ кэша — номер и срок: одинаковые документы создаются один раз, а содержимое различается
    /// по номеру и дате, поэтому реальный парсер извлекает корректные данные.
    /// </summary>
    /// <param name="number">Номер закупки.</param>
    /// <param name="deadline">Срок подачи заявок.</param>
    /// <returns>Содержимое PDF-файла.</returns>
    private byte[] GetAnnouncementPdf(string number, DateOnly deadline)
    {
        (string Number, DateOnly Deadline) key = (number, deadline);

        if (_announcementPdfCache.TryGetValue(key, out byte[]? cached))
            return cached;

        byte[] pdf = PdfTestHelper.CreatePdf(
            "Объявление закупки",
            $"№ закупки: {number}",
            $"Ответственный: {Responsible}",
            string.Format(CultureInfo.InvariantCulture, "Срок подачи: {0:dd.MM.yyyy}", deadline));

        _announcementPdfCache[key] = pdf;
        return pdf;
    }

    /// <summary>
    /// Реалистичный нагрузочный сценарий: 200 писем из пулов данных проходят через
    /// <see cref="EmailReceivedConsumer"/> без единого исключения. Сценарий детерминирован сидом 42,
    /// поэтому проверяются одновременно разнообразие (закупки, контрагенты, дедлайны, «прочие» письма)
    /// и защиты от «мёртвых» веток.
    /// Внутри цикла обработки нет утверждений: сначала собирается статистика и список исключений,
    /// затем выводится диагностика, и только потом выполняются проверки — падение всегда информативно.
    /// </summary>
    [Fact]
    public async Task Consume_RealisticLoadWithVariedData_AllEmailsProcessedWithoutErrors()
    {
        int processedCount = 0;
        Stopwatch stopwatch = Stopwatch.StartNew();

        // Act: полный прогон без Assert внутри цикла, чтобы увидеть всю картину целиком.
        for (int index = 0; index < TotalEmails; index++)
        {
            if (index > 0)
                _timeProvider.Advance(IntervalBetweenEmails);

            EmailReceived message = GenerateEmail();

            if (index == 0)
            {
                // Защита от «мёртвой» ветки: первое письмо обязано создать объявление закупки.
                _announcementsAfterFirstEmail = _announcements;
            }

            try
            {
                // Новый scope на письмо — как у MassTransit на одно сообщение.
                using IServiceScope scope = _serviceProvider.CreateScope();
                EmailReceivedConsumer consumer = scope.ServiceProvider.GetRequiredService<EmailReceivedConsumer>();
                await consumer.Consume(CreateConsumeContext(message).Object);
            }
            catch (Exception exception)
            {
                // Прогон не прерывается: собираем все ошибки, чтобы диагностика была полной.
                _processingErrors.Add(exception);
            }

            processedCount++;
        }

        stopwatch.Stop();

        // Assert-подготовка: состояние InMemory-БД читается отдельным контекстом (данные общие для DI-графа).
        await using AsyncServiceScope assertScope = _serviceProvider.CreateAsyncScope();
        ProcurementDbContext dbContext = assertScope.ServiceProvider.GetRequiredService<ProcurementDbContext>();

        int emailRecords = await dbContext.Emails.CountAsync();
        int announcementRecords = await dbContext.Emails
            .CountAsync(email => email.Classification == EmailClassification.Announcement);
        int proposalRecords = await dbContext.Emails
            .CountAsync(email => email.Classification == EmailClassification.Proposal);
        int otherRecords = await dbContext.Emails
            .CountAsync(email => email.Classification == EmailClassification.Other);
        int instructionRecords = await dbContext.Emails
            .CountAsync(email => email.Classification == EmailClassification.Instruction);
        int errorRecords = await dbContext.Emails
            .CountAsync(email => email.Classification == EmailClassification.Error);
        int processedEmails = await dbContext.Emails.CountAsync(email => email.Status == EmailStatus.Processed);
        int failedEmails = await dbContext.Emails.CountAsync(email => email.Status == EmailStatus.Failed);
        int receivedEmails = await dbContext.Emails.CountAsync(email => email.Status == EmailStatus.Received);
        int distinctMessageIds = await dbContext.Emails.Select(email => email.MessageId).Distinct().CountAsync();
        int attachmentRecords = await dbContext.Attachments.CountAsync();
        int proposalAttachmentRecords = await dbContext.Attachments
            .CountAsync(attachment => attachment.Contractor != null);
        List<ProcurementEntity> procurements = await dbContext.Procurements.ToListAsync();
        List<string> fromAddresses = await dbContext.Emails.Select(email => email.FromAddress).ToListAsync();

        // Ожидаемые значения вычисляются из статистики генератора: прогноз дедлайна в генераторе
        // совпадает с проверкой консьюмера, поэтому расхождение означает дефект обработки, а не «шум».
        int expectedFailed = _proposalFailed + _questionFailed;
        int expectedAttachments = _announcements + _proposalSaved;
        int expectedProcessed = _announcements + _proposalSaved + _questionOther + _homeReplies;
        int contractorRecords = fromAddresses.Count(address =>
            !address.EndsWith("@" + HomeDomain, StringComparison.OrdinalIgnoreCase));
        double contractorShare = emailRecords > 0 ? (double)contractorRecords / emailRecords : 0;

        // Диагностика печатается до проверок: при падении видна полная картина прогона.
        double seconds = stopwatch.Elapsed.TotalSeconds;
        _output.WriteLine("=== Реалистичный нагрузочный сценарий (сид 42) ===");
        _output.WriteLine($"Обработано писем: {processedCount}, исключений: {_processingErrors.Count}.");
        _output.WriteLine(
            $"Объявления: {_announcements}; отклики: {_proposalSaved + _proposalFailed} " +
            $"(принято {_proposalSaved}, просрочено {_proposalFailed}).");
        _output.WriteLine(
            $"Вопросы: {_questionOther + _questionFailed} " +
            $"(в «Прочее» {_questionOther}, просрочено {_questionFailed}); ответы домена: {_homeReplies}.");
        _output.WriteLine(
            $"БД: писем {emailRecords} (Processed {processedEmails}, Failed {failedEmails}), " +
            $"вложений {attachmentRecords}, закупок {procurements.Count}.");
        _output.WriteLine(string.Format(
            CultureInfo.InvariantCulture,
            "Доля писем контрагентов: {0:P1} ({1} из {2}).",
            contractorShare,
            contractorRecords,
            emailRecords));
        _output.WriteLine(
            $"Защиты: пустой пул объявлений — {_forcedNoAnnouncement}, нет вопросов — {_forcedNoQuestions}; " +
            $"объявлений после 1-го письма: {_announcementsAfterFirstEmail}.");
        _output.WriteLine(string.Format(
            CultureInfo.InvariantCulture,
            "Время выполнения: {0:F2} с ({1:F1} писем/с).",
            seconds,
            seconds > 0 ? TotalEmails / seconds : 0));

        foreach (Exception error in _processingErrors)
            _output.WriteLine($"Исключение: {error.GetType().Name}: {error.Message}");

        // 1. Ни одного исключения; все письма учтены в БД ровно по одному разу.
        Assert.Empty(_processingErrors);
        Assert.Equal(TotalEmails, processedCount);
        Assert.Equal(TotalEmails, emailRecords);
        Assert.Equal(emailRecords, distinctMessageIds);
        Assert.Equal(0, receivedEmails);
        Assert.Equal(0, instructionRecords);
        Assert.Equal(TotalEmails, processedEmails + failedEmails);

        // 2. Классификация и баланс вложений: «количество откликов + количество объявлений».
        Assert.Equal(_announcements, announcementRecords);
        Assert.Equal(_proposalSaved, proposalRecords);
        Assert.Equal(_questionOther + _homeReplies, otherRecords);
        Assert.Equal(expectedFailed, failedEmails);
        Assert.Equal(expectedFailed, errorRecords);
        Assert.Equal(expectedProcessed, processedEmails);
        Assert.Equal(expectedAttachments, attachmentRecords);

        // Вложения раскладываются ровно на отклики (есть контрагент) и объявления (контрагента нет).
        Assert.Equal(_proposalSaved, proposalAttachmentRecords);
        Assert.Equal(_announcements, attachmentRecords - proposalAttachmentRecords);

        // 3. Сценарий проверяет не только happy path: есть и «Прочее», и просроченные отклики.
        Assert.True(_proposalFailed > 0, "Ожидались отклики на просроченные закупки (статус Failed).");
        Assert.True(_questionOther + _homeReplies > 0, "Ожидались письма, сохранённые как «Прочее».");
        Assert.True(_homeReplies > 0, "Ветка ответа домашнего домена на вопрос контрагента не использована.");

        // 4. Разнообразие: не более десяти закупок, номера из пула, сроки разные (есть прошлые и будущие).
        Assert.InRange(procurements.Count, 1, ProcurementNumbers.Length);
        Assert.Equal(
            Math.Min(_announcements, ProcurementNumbers.Length),
            procurements.Select(procurement => procurement.Number).Distinct(StringComparer.Ordinal).Count());
        Assert.All(procurements, procurement => Assert.Contains(procurement.Number, ProcurementNumbers));
        Assert.True(
            procurements.Select(procurement => procurement.Deadline).Distinct().Count() > 1,
            "Дедлайны закупок должны различаться (используется пул из пяти дат).");

        DateOnly startDate = DateOnly.FromDateTime(StartTime.UtcDateTime);
        Assert.Contains(
            procurements,
            procurement => procurement.Deadline.HasValue && procurement.Deadline.Value < startDate);
        Assert.Contains(
            procurements,
            procurement => procurement.Deadline.HasValue && procurement.Deadline.Value >= startDate);

        // 5. Защиты от «мёртвых» веток: первое письмо всегда объявление, пул объявлений не пуст.
        Assert.Equal(1, _announcementsAfterFirstEmail);
        Assert.InRange(_forcedNoAnnouncement, 0, 1);
        Assert.True(
            _announcements >= ProcurementNumbers.Length,
            "Пул номеров закупок должен быть объявлен полностью.");

        // 6. Доля контрагентов ≈ 80% (защита №1 переводит максимум одно письмо в домашний домен).
        Assert.Equal(_contractorEmails, contractorRecords);
        Assert.InRange(contractorShare, 0.75, 0.85);

        // 7. Каждое отклонённое письмо порождает ровно один автоответ (ТЗ §3.2.2).
        _publishEndpointMock.Verify(
            endpoint => endpoint.Publish(It.IsAny<AutoReplyRequired>(), It.IsAny<CancellationToken>()),
            Times.Exactly(expectedFailed));

        // 8. Производительность в разумных пределах.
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
