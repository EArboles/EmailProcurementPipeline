using System.Text;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Procurement.Data;
using Procurement.Data.Entities;
using Procurement.Shared.Interfaces;
using Procurement.Shared.Messages;
using Procurement.Shared.Models;
using Storage.Worker.Configuration;
using Storage.Worker.Consumers;
using Storage.Worker.Models;
using Storage.Worker.Services;

namespace Storage.Worker.Tests;

/// <summary>
/// Набор юнит-тестов для <see cref="EmailReceivedConsumer"/>.
/// Проверяет четыре сценария обработки письма (ТЗ §3.2.1, §3.2.2, §7.2):
/// объявление закупки от домашнего домена, отклик по несуществующей закупке,
/// отклик после истечения срока подачи заявок и успешный отклик контрагента.
/// Дополнительно проверяются идемпотентность по <c>MessageId</c>, переторжка и работа с PDF.
/// </summary>
public sealed class EmailReceivedConsumerTests : IDisposable
{
    /// <summary>
    /// Номер закупки, корректно извлекаемый из темы письма по regex из ТЗ (§6).
    /// </summary>
    private const string ProcurementNumber = "ЗК-2024-00123";

    /// <summary>
    /// Номер закупки из темы письма, отличный от номера из PDF-документа:
    /// используется для проверки приоритета источников <c>Procurement:NumberSources</c>.
    /// </summary>
    private const string SubjectProcurementNumber = "ЗК-2024-77777";

    /// <summary>
    /// Домашний домен: письма с него считаются объявлениями закупок (ТЗ §3.2.1).
    /// </summary>
    private const string HomeDomain = "home-domain.local";

    /// <summary>
    /// Адрес отправителя с домашнего домена.
    /// </summary>
    private const string HomeSenderAddress = "ivanov@home-domain.local";

    /// <summary>
    /// Адрес отправителя-контрагента.
    /// </summary>
    private const string ContractorAddress = "contractor@romashka.ru";

    /// <summary>
    /// Домен контрагента, который консьюмер извлекает из адреса отправителя и использует как папку.
    /// </summary>
    private const string ContractorDomain = "romashka.ru";

    /// <summary>
    /// Причина автоответа: закупка не найдена (ТЗ §3.2.2).
    /// </summary>
    private const string ReasonProcurementNotFound = "Закупка не найдена";

    /// <summary>
    /// Причина автоответа: срок подачи заявок истёк (ТЗ §3.2.2).
    /// </summary>
    private const string ReasonDeadlineExpired = "Срок истек";

    /// <summary>
    /// ФИО ответственного за закупку, которое «извлекает» мок парсера PDF.
    /// </summary>
    private const string Responsible = "Иванов И.И.";

    /// <summary>
    /// Путь, который возвращает мок файлового хранилища при сохранении вложения.
    /// </summary>
    private const string SavedPath = "2024/ЗК-2024-00123/romashka.ru/proposal.pdf";

    /// <summary>
    /// Фиксированное «текущее» время теста (UTC): позволяет проверять метки времени
    /// и сдвигать время вперёд через <see cref="FakeTimeProvider"/>.
    /// </summary>
    private static readonly DateTimeOffset TestNow = new(2026, 5, 10, 12, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// Настройки почты, передаваемые консьюмеру. Имена целевых папок в проверках берутся
    /// из этого же экземпляра, чтобы тесты не дублировали литералы и зависели от конфигурации.
    /// </summary>
    private static readonly MailSettings TestMailSettings = new()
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
    /// Виртуальное время теста, передаваемое в консьюмер.
    /// </summary>
    private readonly FakeTimeProvider _timeProvider = new(TestNow);

    /// <summary>
    /// Текущее время UTC по виртуальным часам теста.
    /// </summary>
    private DateTime UtcNow => _timeProvider.GetUtcNow().UtcDateTime;

    /// <summary>
    /// Контекст БД EF Core InMemory, уникальная база для каждого экземпляра теста.
    /// </summary>
    private readonly ProcurementDbContext _dbContext;

    /// <summary>
    /// Мок сервиса файлового хранилища.
    /// </summary>
    private readonly Mock<IFileStorageService> _fileStorageMock = new();

    /// <summary>
    /// Мок сервиса извлечения данных закупки из PDF.
    /// </summary>
    private readonly Mock<IPdfParserService> _pdfParserMock = new();

    /// <summary>
    /// Мок публикации событий (используется для проверки <see cref="AutoReplyRequired"/>).
    /// </summary>
    private readonly Mock<IPublishEndpoint> _publishEndpointMock = new();

    /// <summary>
    /// Мок маршрутизатора писем (используется для проверки перемещения в папку, ТЗ §3.2.4).
    /// </summary>
    private readonly Mock<IMailRouter> _mailRouterMock = new();

    /// <summary>
    /// Создаёт изолированный InMemory-контекст БД и настраивает моки по умолчанию:
    /// парсер PDF успешно извлекает данные закупки, файловое хранилище возвращает путь,
    /// публикация событий завершается успешно.
    /// </summary>
    public EmailReceivedConsumerTests()
    {
        DbContextOptions<ProcurementDbContext> options = new DbContextOptionsBuilder<ProcurementDbContext>()
            .UseInMemoryDatabase($"EmailReceivedConsumerTests_{Guid.NewGuid():N}")
            .Options;

        _dbContext = new ProcurementDbContext(options);

        SetupParserResult(ParseStatus.Success);

        _fileStorageMock
            .Setup(service => service.SaveAttachmentAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>(),
                It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SavedPath);

        _publishEndpointMock
            .Setup(endpoint => endpoint.Publish(It.IsAny<AutoReplyRequired>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _mailRouterMock
            .Setup(router => router.MoveToFolderAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
    }

    /// <summary>
    /// Настраивает мок парсера PDF на возврат заданного статуса извлечения данных.
    /// </summary>
    /// <param name="status">Статус извлечения данных закупки.</param>
    /// <param name="type">Тип закупки, который «извлекается» из документа.</param>
    private void SetupParserResult(ParseStatus status, ProcurementType type = ProcurementType.Primary)
    {
        ParseResult result = status switch
        {
            ParseStatus.Success => ParseResult.Success(new ProcurementData
            {
                Number = ProcurementNumber,
                Responsible = Responsible,
                Deadline = new DateOnly(2024, 12, 1),
                Type = type
            }),
            ParseStatus.NoDataFound => ParseResult.NoDataFound("В документе не найдены обязательные поля."),
            _ => ParseResult.InvalidDocument("Файл повреждён.")
        };

        _pdfParserMock
            .Setup(parser => parser.ParseAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(result);
    }

    /// <summary>
    /// Освобождает контекст БД после теста.
    /// </summary>
    public void Dispose() => _dbContext.Dispose();

    /// <summary>
    /// Создаёт тестируемый консьюмер с InMemory-контекстом БД, моками файлового хранилища,
    /// парсера PDF и публикации событий. Домашний домен задаётся через настройки <c>Mail</c>.
    /// </summary>
    /// <param name="numberSources">
    /// Источники номера закупки (<c>Procurement:NumberSources</c>). По умолчанию — <c>["Subject", "Pdf"]</c>.
    /// </param>
    /// <returns>Экземпляр <see cref="EmailReceivedConsumer"/>.</returns>
    private EmailReceivedConsumer CreateConsumer(IEnumerable<string>? numberSources = null) =>
        new(
            NullLogger<EmailReceivedConsumer>.Instance,
            _dbContext,
            _fileStorageMock.Object,
            _pdfParserMock.Object,
            Options.Create(TestMailSettings),
            Options.Create(new ProcurementSettings
            {
                NumberRegex = @"\b[А-ЯA-Z]{2,4}-\d{4}-\d{3,6}\b",
                NumberSources = numberSources is null ? ["Subject", "Pdf"] : [.. numberSources],
                RebookingKeyword = "Переторжка"
            }),
            _publishEndpointMock.Object,
            Options.Create(new RoutingSettings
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
            }),
            _mailRouterMock.Object,
            _timeProvider);

    /// <summary>
    /// Создаёт мок <see cref="ConsumeContext{T}"/> для переданного сообщения.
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
    /// Создаёт тестовое событие <see cref="EmailReceived"/> от домашнего домена (объявление закупки).
    /// </summary>
    /// <param name="messageId">Идентификатор письма.</param>
    /// <param name="subject">Тема письма.</param>
    /// <param name="attachments">Вложения письма.</param>
    /// <returns>Событие с данными письма.</returns>
    private static EmailReceived CreateAnnouncement(Guid messageId, string subject, params EmailAttachment[] attachments) =>
        CreateMessage(messageId, HomeSenderAddress, subject, attachments);

    /// <summary>
    /// Создаёт тестовое событие <see cref="EmailReceived"/> от контрагента (отклик).
    /// </summary>
    /// <param name="messageId">Идентификатор письма.</param>
    /// <param name="subject">Тема письма.</param>
    /// <param name="attachments">Вложения письма.</param>
    /// <returns>Событие с данными письма.</returns>
    private static EmailReceived CreateProposal(Guid messageId, string subject, params EmailAttachment[] attachments) =>
        CreateMessage(messageId, ContractorAddress, subject, attachments);

    /// <summary>
    /// Создаёт тестовое событие <see cref="EmailReceived"/> с заданным отправителем.
    /// </summary>
    /// <param name="messageId">Идентификатор письма.</param>
    /// <param name="from">Адрес отправителя.</param>
    /// <param name="subject">Тема письма.</param>
    /// <param name="attachments">Вложения письма.</param>
    /// <returns>Событие с данными письма.</returns>
    private static EmailReceived CreateMessage(Guid messageId, string from, string subject, params EmailAttachment[] attachments) => new()
    {
        MessageId = messageId,
        From = from,
        Subject = subject,
        ReceivedAt = new DateTime(2024, 5, 20, 10, 15, 0, DateTimeKind.Utc),
        Attachments = [.. attachments]
    };

    /// <summary>
    /// Создаёт тестовое вложение.
    /// </summary>
    /// <param name="name">Имя файла.</param>
    /// <param name="content">Текстовое содержимое файла.</param>
    /// <param name="contentType">MIME-тип вложения.</param>
    /// <returns>Вложение письма.</returns>
    private static EmailAttachment CreateAttachment(
        string name = "proposal.pdf",
        string content = "PDF-содержимое",
        string contentType = "application/pdf")
    {
        byte[] bytes = Encoding.UTF8.GetBytes(content);
        return new EmailAttachment
        {
            Name = name,
            ContentType = contentType,
            SizeBytes = bytes.Length,
            Content = bytes
        };
    }

    /// <summary>
    /// Добавляет в тестовую БД закупку с заданным сроком подачи заявок.
    /// </summary>
    /// <param name="number">Номер закупки.</param>
    /// <param name="deadline">Срок подачи заявок.</param>
    /// <param name="type">Тип закупки (<c>Primary</c> или <c>Rebooking</c>).</param>
    private async Task SeedProcurementAsync(string number, DateOnly? deadline, string type = nameof(ProcurementType.Primary))
    {
        _dbContext.Procurements.Add(new ProcurementEntity
        {
            Number = number,
            Type = type,
            Responsible = Responsible,
            Deadline = deadline,
            State = "Open",
            CreatedAt = UtcNow.AddDays(-1),
            UpdatedAt = UtcNow.AddDays(-1)
        });

        await _dbContext.SaveChangesAsync();
    }

    /// <summary>
    /// Проверяет, что сохранение вложений в файловое хранилище не вызывалось.
    /// </summary>
    private void VerifyAttachmentNeverSaved() =>
        _fileStorageMock.Verify(
            service => service.SaveAttachmentAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>(),
                It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);

    /// <summary>
    /// Проверяет, что событие <see cref="AutoReplyRequired"/> не публиковалось.
    /// </summary>
    private void VerifyAutoReplyNeverPublished() =>
        _publishEndpointMock.Verify(
            endpoint => endpoint.Publish(It.IsAny<AutoReplyRequired>(), It.IsAny<CancellationToken>()),
            Times.Never);

    /// <summary>
    /// Проверяет, что событие <see cref="AutoReplyRequired"/> опубликовано ровно один раз
    /// с ожидаемыми идентификатором письма, получателем, причиной, временем создания
    /// и идентификатором корреляции (по умолчанию совпадает с идентификатором письма).
    /// </summary>
    /// <param name="messageId">Идентификатор исходного письма.</param>
    /// <param name="recipientEmail">Адрес получателя автоответа.</param>
    /// <param name="reason">Причина автоответа.</param>
    private void VerifyAutoReplyPublished(Guid messageId, string recipientEmail, string reason) =>
        _publishEndpointMock.Verify(
            endpoint => endpoint.Publish(
                It.Is<AutoReplyRequired>(autoReply =>
                    autoReply.MessageId == messageId
                    && autoReply.RecipientEmail == recipientEmail
                    && autoReply.Reason == reason
                    && autoReply.OccurredAt == UtcNow
                    && autoReply.CorrelationId == messageId.ToString()),
                It.IsAny<CancellationToken>()),
            Times.Once);

    /// <summary>
    /// Проверяет, что письмо перемещено ровно один раз в указанную папку (ТЗ §3.3.4).
    /// </summary>
    /// <param name="messageId">Идентификатор письма.</param>
    /// <param name="folder">Ожидаемое имя папки.</param>
    private void VerifyMovedToFolder(Guid messageId, string folder) =>
        _mailRouterMock.Verify(
            router => router.MoveToFolderAsync(
                It.Is<Guid>(id => id == messageId),
                It.Is<string>(name => name == folder),
                It.IsAny<CancellationToken>()),
            Times.Once);

    /// <summary>
    /// Сценарий 1 (объявление): письмо с домашнего домена с номером закупки и PDF.
    /// Вложения сохраняются в корень папки закупки (пустой contractorName), письмо получает статус <c>Processed</c>,
    /// закупка добавляется в БД, автоответ не публикуется (ТЗ §3.2.1, §7.2).
    /// </summary>
    [Fact]
    public async Task Consume_AnnouncementFromHomeDomain_SavesAttachmentsToProcurementRootAndStoresProcessedRecord()
    {
        // Arrange
        Guid messageId = Guid.NewGuid();
        EmailAttachment attachment = CreateAttachment("documentation.pdf", "PDF-документация закупки");
        EmailReceived message = CreateAnnouncement(messageId, $"Объявление закупки {ProcurementNumber}", attachment);

        byte[]? savedContent = null;
        _fileStorageMock
            .Setup(service => service.SaveAttachmentAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>(),
                It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback((string _, string _, bool _, Stream stream, string _, CancellationToken _) =>
            {
                using MemoryStream copy = new MemoryStream();
                stream.CopyTo(copy);
                savedContent = copy.ToArray();
            })
            .ReturnsAsync(SavedPath);

        EmailReceivedConsumer consumer = CreateConsumer();

        // Act
        await consumer.Consume(CreateConsumeContext(message).Object);

        // Assert: вложение сохранено в корень папки закупки (contractorName пустой), без переторжки.
        _fileStorageMock.Verify(
            service => service.SaveAttachmentAsync(
                It.Is<string>(number => number == ProcurementNumber),
                It.Is<string>(contractor => string.IsNullOrEmpty(contractor)),
                It.Is<bool>(isRebooking => !isRebooking),
                It.IsAny<Stream>(),
                It.Is<string>(fileName => fileName == attachment.Name),
                It.IsAny<CancellationToken>()),
            Times.Once);

        Assert.NotNull(savedContent);
        Assert.Equal(attachment.Content, savedContent);

        // Assert: парсер PDF вызван, закупка сохранена (ТЗ §8).
        _pdfParserMock.Verify(
            parser => parser.ParseAsync(It.Is<byte[]>(content => content.SequenceEqual(attachment.Content)), It.IsAny<CancellationToken>()),
            Times.Once);

        ProcurementEntity procurement = await _dbContext.Procurements.SingleAsync();
        Assert.Equal(ProcurementNumber, procurement.Number);
        Assert.Equal(nameof(ProcurementType.Primary), procurement.Type);
        Assert.Equal(Responsible, procurement.Responsible);
        Assert.Equal(new DateOnly(2024, 12, 1), procurement.Deadline);
        Assert.Equal("Open", procurement.State);

        // Assert: письмо сохранено со статусом Processed, автоответ не требуется.
        EmailEntity entity = await _dbContext.Emails.SingleAsync();
        Assert.Equal(messageId, entity.MessageId);
        Assert.Equal(HomeSenderAddress, entity.FromAddress);
        Assert.Equal(EmailStatus.Processed, entity.Status);
        Assert.Equal(EmailClassification.Announcement, entity.Classification);

        // Assert: метаданные вложения сохранены в таблице attachments и привязаны к закупке (ТЗ §8).
        AttachmentEntity savedAttachment = await _dbContext.Attachments.SingleAsync();
        Assert.Equal(messageId, savedAttachment.MessageId);
        Assert.Equal(procurement.Id, savedAttachment.ProcurementId);
        Assert.Equal(attachment.Name, savedAttachment.FileName);
        Assert.False(string.IsNullOrWhiteSpace(savedAttachment.StoragePath));
        Assert.Null(savedAttachment.Contractor);

        VerifyAutoReplyNeverPublished();
    }

    /// <summary>
    /// Маршрутизация оригинала объявления (ТЗ §3.3.4): после успешной обработки письмо
    /// с домашнего домена перемещается в папку «Обработано (Домашний домен)».
    /// </summary>
    [Fact]
    public async Task Consume_AnnouncementFromHomeDomain_MovesEmailToProcessedHomeDomainFolder()
    {
        // Arrange
        Guid messageId = Guid.NewGuid();
        EmailReceived message = CreateAnnouncement(
            messageId,
            $"Объявление закупки {ProcurementNumber}",
            CreateAttachment("documentation.pdf", "PDF-документация закупки"));

        EmailReceivedConsumer consumer = CreateConsumer();

        // Act
        await consumer.Consume(CreateConsumeContext(message).Object);

        // Assert: письмо перемещено в папку обработанных писем домашнего домена.
        VerifyMovedToFolder(messageId, TestMailSettings.ProcessedHomeDomainFolder);

        EmailEntity entity = await _dbContext.Emails.SingleAsync();
        Assert.Equal(EmailStatus.Processed, entity.Status);
        Assert.Equal(EmailClassification.Announcement, entity.Classification);
    }

    /// <summary>
    /// Домен отправителя сравнивается с <c>Mail:HomeDomain</c> без учёта регистра (ТЗ §3.2.1).
    /// </summary>
    [Fact]
    public async Task Consume_AnnouncementWithDifferentCaseDomain_IsTreatedAsAnnouncement()
    {
        // Arrange
        Guid messageId = Guid.NewGuid();
        EmailReceived message = CreateMessage(
            messageId,
            "IVANOV@Home-Domain.LOCAL",
            $"Объявление закупки {ProcurementNumber}",
            CreateAttachment());

        EmailReceivedConsumer consumer = CreateConsumer();

        // Act
        await consumer.Consume(CreateConsumeContext(message).Object);

        // Assert: письмо обработано как объявление, автоответ не публикуется.
        _fileStorageMock.Verify(
            service => service.SaveAttachmentAsync(
                It.IsAny<string>(), It.Is<string>(contractor => string.IsNullOrEmpty(contractor)),
                It.IsAny<bool>(), It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Once);

        EmailEntity entity = await _dbContext.Emails.SingleAsync();
        Assert.Equal(EmailStatus.Processed, entity.Status);
        VerifyAutoReplyNeverPublished();
    }

    /// <summary>
    /// Объявление, где номер закупки указан только в PDF (в теме номера нет):
    /// номер из документа приоритетнее, вложения сохраняются в папку закупки, письмо — <c>Processed</c>.
    /// </summary>
    [Fact]
    public async Task Consume_AnnouncementWithNumberOnlyInPdf_SavesToProcurementFolderFromPdf()
    {
        // Arrange
        Guid messageId = Guid.NewGuid();
        EmailReceived message = CreateAnnouncement(messageId, "Объявление закупки (номер в документации)", CreateAttachment());

        EmailReceivedConsumer consumer = CreateConsumer();

        // Act
        await consumer.Consume(CreateConsumeContext(message).Object);

        // Assert
        _fileStorageMock.Verify(
            service => service.SaveAttachmentAsync(
                It.Is<string>(number => number == ProcurementNumber),
                It.Is<string>(contractor => string.IsNullOrEmpty(contractor)),
                It.IsAny<bool>(), It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Once);

        EmailEntity entity = await _dbContext.Emails.SingleAsync();
        Assert.Equal(EmailStatus.Processed, entity.Status);
    }

    /// <summary>
    /// Номер закупки не найден ни в PDF, ни в теме письма: это не ошибка (например, ответ сотрудника),
    /// письмо сохраняется со статусом <c>Processed</c> и классификацией <c>Other</c>,
    /// вложения не сохраняются, автоответ не публикуется, оригинал перемещается
    /// в папку «Прочее» из конфигурации (ТЗ §3.2.4, §7.3, §3.3.4).
    /// </summary>
    [Fact]
    public async Task Consume_AnnouncementWithoutProcurementNumber_ClassifiedAsOtherAndMovedToOtherFolder()
    {
        // Arrange
        SetupParserResult(ParseStatus.NoDataFound);

        Guid messageId = Guid.NewGuid();
        EmailReceived message = CreateAnnouncement(messageId, "Объявление закупки без номера", CreateAttachment());

        EmailReceivedConsumer consumer = CreateConsumer();

        // Act
        await consumer.Consume(CreateConsumeContext(message).Object);

        // Assert: вложения на диск не сохраняются (в папку «Без-номера» файлы не попадают).
        VerifyAttachmentNeverSaved();
        VerifyAutoReplyNeverPublished();
        Assert.Equal(0, await _dbContext.Procurements.CountAsync());

        EmailEntity entity = await _dbContext.Emails.SingleAsync();
        Assert.Equal(EmailStatus.Processed, entity.Status);
        Assert.Equal(EmailClassification.Other, entity.Classification);
        Assert.Equal(0, await _dbContext.Attachments.CountAsync());

        // Assert: оригинал перемещён в папку «Прочее», имя которой задано в MailSettings.
        VerifyMovedToFolder(messageId, TestMailSettings.OtherFolder);
    }

    /// <summary>
    /// PDF прочитан, но обязательных полей нет, а номер присутствует в теме письма:
    /// объявление всё равно обрабатывается по номеру из темы (ТЗ §3.2.1).
    /// </summary>
    [Fact]
    public async Task Consume_AnnouncementWithPdfWithoutDataButSubjectNumber_StoresProcessedRecord()
    {
        // Arrange
        SetupParserResult(ParseStatus.NoDataFound);

        Guid messageId = Guid.NewGuid();
        EmailReceived message = CreateAnnouncement(messageId, $"Объявление закупки {ProcurementNumber}", CreateAttachment());

        EmailReceivedConsumer consumer = CreateConsumer();

        // Act
        await consumer.Consume(CreateConsumeContext(message).Object);

        // Assert: файлы сохранены по номеру из темы, закупка не создаётся (нет данных из PDF).
        _fileStorageMock.Verify(
            service => service.SaveAttachmentAsync(
                It.Is<string>(number => number == ProcurementNumber),
                It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Once);

        EmailEntity entity = await _dbContext.Emails.SingleAsync();
        Assert.Equal(EmailStatus.Processed, entity.Status);
        Assert.Equal(0, await _dbContext.Procurements.CountAsync());
    }

    /// <summary>
    /// Источники номера <c>["Subject", "Pdf"]</c>: номер из темы письма приоритетнее номера из PDF.
    /// Папка вложения и запись закупки ведутся под номером из темы (ТЗ §6, §7.1).
    /// </summary>
    [Fact]
    public async Task Consume_NumberSourcesSubjectFirst_TakesNumberFromSubject()
    {
        // Arrange: парсер PDF извлекает другой номер (ProcurementNumber), в теме — SubjectProcurementNumber.
        Guid messageId = Guid.NewGuid();
        EmailReceived message = CreateAnnouncement(
            messageId,
            $"Объявление закупки {SubjectProcurementNumber}",
            CreateAttachment());

        EmailReceivedConsumer consumer = CreateConsumer(["Subject", "Pdf"]);

        // Act
        await consumer.Consume(CreateConsumeContext(message).Object);

        // Assert: файлы и закупка привязаны к номеру из темы письма.
        _fileStorageMock.Verify(
            service => service.SaveAttachmentAsync(
                It.Is<string>(number => number == SubjectProcurementNumber),
                It.Is<string>(contractor => string.IsNullOrEmpty(contractor)),
                It.IsAny<bool>(), It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Once);

        ProcurementEntity procurement = await _dbContext.Procurements.SingleAsync();
        Assert.Equal(SubjectProcurementNumber, procurement.Number);
        Assert.Equal(Responsible, procurement.Responsible);

        EmailEntity entity = await _dbContext.Emails.SingleAsync();
        Assert.Equal(EmailStatus.Processed, entity.Status);
        Assert.Equal(EmailClassification.Announcement, entity.Classification);
    }

    /// <summary>
    /// Источники номера <c>["Pdf", "Subject"]</c>: номер из PDF приоритетнее номера из темы письма.
    /// Папка вложения и запись закупки ведутся под номером из документа (ТЗ §6, §7.1).
    /// </summary>
    [Fact]
    public async Task Consume_NumberSourcesPdfFirst_TakesNumberFromPdf()
    {
        // Arrange: в теме — SubjectProcurementNumber, парсер PDF возвращает ProcurementNumber.
        Guid messageId = Guid.NewGuid();
        EmailReceived message = CreateAnnouncement(
            messageId,
            $"Объявление закупки {SubjectProcurementNumber}",
            CreateAttachment());

        EmailReceivedConsumer consumer = CreateConsumer(["Pdf", "Subject"]);

        // Act
        await consumer.Consume(CreateConsumeContext(message).Object);

        // Assert: файлы и закупка привязаны к номеру из PDF.
        _fileStorageMock.Verify(
            service => service.SaveAttachmentAsync(
                It.Is<string>(number => number == ProcurementNumber),
                It.Is<string>(contractor => string.IsNullOrEmpty(contractor)),
                It.IsAny<bool>(), It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Once);

        ProcurementEntity procurement = await _dbContext.Procurements.SingleAsync();
        Assert.Equal(ProcurementNumber, procurement.Number);

        EmailEntity entity = await _dbContext.Emails.SingleAsync();
        Assert.Equal(EmailStatus.Processed, entity.Status);
    }

    /// <summary>
    /// Источники номера <c>["Pdf", "Subject"]</c>, но PDF не содержит данных:
    /// номер берётся из следующего включённого источника — темы письма (ТЗ §6).
    /// </summary>
    [Fact]
    public async Task Consume_NumberSourcesPdfFirstWithoutPdfData_FallsBackToSubjectNumber()
    {
        // Arrange
        SetupParserResult(ParseStatus.NoDataFound);

        Guid messageId = Guid.NewGuid();
        EmailReceived message = CreateAnnouncement(
            messageId,
            $"Объявление закупки {SubjectProcurementNumber}",
            CreateAttachment());

        EmailReceivedConsumer consumer = CreateConsumer(["Pdf", "Subject"]);

        // Act
        await consumer.Consume(CreateConsumeContext(message).Object);

        // Assert: использован номер из темы, закупка не создаётся (данных из PDF нет).
        _fileStorageMock.Verify(
            service => service.SaveAttachmentAsync(
                It.Is<string>(number => number == SubjectProcurementNumber),
                It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Once);

        Assert.Equal(0, await _dbContext.Procurements.CountAsync());

        EmailEntity entity = await _dbContext.Emails.SingleAsync();
        Assert.Equal(EmailStatus.Processed, entity.Status);
    }

    /// <summary>
    /// Источники номера <c>["Subject"]</c> (PDF исключён): номер из документа игнорируется,
    /// даже если парсинг успешен; остальные данные закупки (ответственный, срок, тип) из PDF сохраняются
    /// под номером из темы письма (ТЗ §6, §7.1).
    /// </summary>
    [Fact]
    public async Task Consume_NumberSourcesWithoutPdf_UsesSubjectNumberAndKeepsPdfData()
    {
        // Arrange
        Guid messageId = Guid.NewGuid();
        EmailReceived message = CreateAnnouncement(
            messageId,
            $"Объявление закупки {SubjectProcurementNumber}",
            CreateAttachment());

        EmailReceivedConsumer consumer = CreateConsumer(["Subject"]);

        // Act
        await consumer.Consume(CreateConsumeContext(message).Object);

        // Assert
        _fileStorageMock.Verify(
            service => service.SaveAttachmentAsync(
                It.Is<string>(number => number == SubjectProcurementNumber),
                It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Once);

        ProcurementEntity procurement = await _dbContext.Procurements.SingleAsync();
        Assert.Equal(SubjectProcurementNumber, procurement.Number);
        Assert.Equal(Responsible, procurement.Responsible);
        Assert.Equal(new DateOnly(2024, 12, 1), procurement.Deadline);
    }

    /// <summary>
    /// Источники номера <c>["Pdf"]</c> (тема исключена), а в PDF данных нет:
    /// номер не найден ни в одном включённом источнике — это не ошибка, письмо сохраняется
    /// как <c>Processed</c>/<c>Other</c>, вложения не сохраняются, оригинал уходит в «Прочее» (ТЗ §6, §7.3).
    /// </summary>
    [Fact]
    public async Task Consume_NumberSourcesPdfOnlyWithoutPdfData_ClassifiedAsOtherAndSkipsFiles()
    {
        // Arrange
        SetupParserResult(ParseStatus.NoDataFound);

        Guid messageId = Guid.NewGuid();
        EmailReceived message = CreateAnnouncement(
            messageId,
            $"Объявление закупки {SubjectProcurementNumber}",
            CreateAttachment());

        EmailReceivedConsumer consumer = CreateConsumer(["Pdf"]);

        // Act
        await consumer.Consume(CreateConsumeContext(message).Object);

        // Assert
        VerifyAttachmentNeverSaved();
        VerifyAutoReplyNeverPublished();
        Assert.Equal(0, await _dbContext.Procurements.CountAsync());

        EmailEntity entity = await _dbContext.Emails.SingleAsync();
        Assert.Equal(EmailStatus.Processed, entity.Status);
        Assert.Equal(EmailClassification.Other, entity.Classification);
        Assert.Equal(0, await _dbContext.Attachments.CountAsync());

        VerifyMovedToFolder(messageId, TestMailSettings.OtherFolder);
    }

    /// <summary>
    /// Письмо-объявление без вложений не является ошибкой (ТЗ §7.3):
    /// файлы не сохраняются, письмо получает статус <c>Processed</c>.
    /// </summary>
    [Fact]
    public async Task Consume_AnnouncementWithoutAttachments_StoresProcessedRecordAndSkipsFiles()
    {
        // Arrange
        Guid messageId = Guid.NewGuid();
        EmailReceived message = CreateAnnouncement(messageId, $"Закупка {ProcurementNumber} без вложений");

        EmailReceivedConsumer consumer = CreateConsumer();

        // Act
        await consumer.Consume(CreateConsumeContext(message).Object);

        // Assert
        VerifyAttachmentNeverSaved();
        VerifyAutoReplyNeverPublished();

        EmailEntity entity = await _dbContext.Emails.SingleAsync();
        Assert.Equal(EmailStatus.Processed, entity.Status);
    }

    /// <summary>
    /// Переторжка: вложения объявления сохраняются без папки контрагента,
    /// но с признаком <c>isRebooking = true</c> (путь <c>{Год}/{Номер}/Переторжка/</c>), ТЗ §3.2.3, §7.2.
    /// </summary>
    [Fact]
    public async Task Consume_RebookingAnnouncement_PassesRebookingFlagAndNoContractorFolder()
    {
        // Arrange
        SetupParserResult(ParseStatus.Success, ProcurementType.Rebooking);

        Guid messageId = Guid.NewGuid();
        EmailAttachment attachment = CreateAttachment();
        EmailReceived message = CreateAnnouncement(messageId, $"Переторжка по закупке {ProcurementNumber}", attachment);

        EmailReceivedConsumer consumer = CreateConsumer();

        // Act
        await consumer.Consume(CreateConsumeContext(message).Object);

        // Assert
        _fileStorageMock.Verify(
            service => service.SaveAttachmentAsync(
                It.Is<string>(number => number == ProcurementNumber),
                It.Is<string>(contractor => string.IsNullOrEmpty(contractor)),
                It.Is<bool>(isRebooking => isRebooking),
                It.IsAny<Stream>(),
                It.Is<string>(fileName => fileName == attachment.Name),
                It.IsAny<CancellationToken>()),
            Times.Once);

        ProcurementEntity procurement = await _dbContext.Procurements.SingleAsync();
        Assert.Equal(nameof(ProcurementType.Rebooking), procurement.Type);
    }

    /// <summary>
    /// Идемпотентность: если <c>MessageId</c> уже есть в БД, консьюмер выходит без сохранения
    /// вложений, без публикации автоответа и без создания дубликата записи (ТЗ §4.1, §7.4).
    /// </summary>
    [Fact]
    public async Task Consume_DuplicateMessageId_ReturnsWithoutSavingAttachmentOrPublishing()
    {
        // Arrange
        Guid messageId = Guid.NewGuid();
        const EmailStatus existingStatus = EmailStatus.Ignored;

        _dbContext.Emails.Add(new EmailEntity
        {
            MessageId = messageId,
            FromAddress = HomeSenderAddress,
            Subject = $"Объявление закупки {ProcurementNumber}",
            ReceivedAt = UtcNow.AddMinutes(-5),
            Status = existingStatus
        });
        await _dbContext.SaveChangesAsync();

        EmailReceived message = CreateAnnouncement(messageId, $"Объявление закупки {ProcurementNumber}", CreateAttachment());

        EmailReceivedConsumer consumer = CreateConsumer();

        // Act
        await consumer.Consume(CreateConsumeContext(message).Object);

        // Assert
        VerifyAttachmentNeverSaved();
        VerifyAutoReplyNeverPublished();
        Assert.Equal(1, await _dbContext.Emails.CountAsync());

        EmailEntity entity = await _dbContext.Emails.SingleAsync();
        Assert.Equal(existingStatus, entity.Status);
    }

    /// <summary>
    /// Сценарий 2 (отклик по несуществующей закупке): закупка с номером из темы не найдена в БД.
    /// Письмо сохраняется со статусом <c>Error</c>, файлы не сохраняются,
    /// публикуется <see cref="AutoReplyRequired"/> с причиной «Закупка не найдена» (ТЗ §3.2.2),
    /// оригинал перемещается в папку «Ошибки (Контрагенты)» (ТЗ §3.3.4).
    /// </summary>
    [Fact]
    public async Task Consume_ProposalForMissingProcurement_StoresErrorAndPublishesAutoReply()
    {
        // Arrange
        Guid messageId = Guid.NewGuid();
        EmailReceived message = CreateProposal(
            messageId,
            $"Предложение по закупке {ProcurementNumber}",
            CreateAttachment("proposal.pdf", "Коммерческое предложение"));

        EmailReceivedConsumer consumer = CreateConsumer();

        // Act
        await consumer.Consume(CreateConsumeContext(message).Object);

        // Assert: файлы не сохранены, письмо в статусе Error.
        VerifyAttachmentNeverSaved();

        EmailEntity entity = await _dbContext.Emails.SingleAsync();
        Assert.Equal(messageId, entity.MessageId);
        Assert.Equal(ContractorAddress, entity.FromAddress);
        Assert.Equal(EmailStatus.Failed, entity.Status);

        // Assert: оригинал перемещён в папку ошибок контрагентов.
        VerifyMovedToFolder(messageId, TestMailSettings.ErrorsContractorsFolder);

        // Assert: опубликовано событие автоответа с корректными полями.
        VerifyAutoReplyPublished(messageId, ContractorAddress, ReasonProcurementNotFound);
    }

    /// <summary>
    /// Отклик без номера закупки в теме: закупку найти невозможно, поэтому это тот же случай
    /// «Закупка не найдена» — письмо в статусе <c>Error</c> и событие <see cref="AutoReplyRequired"/>.
    /// </summary>
    [Fact]
    public async Task Consume_ProposalWithoutProcurementNumber_StoresErrorAndPublishesAutoReply()
    {
        // Arrange
        Guid messageId = Guid.NewGuid();
        EmailReceived message = CreateProposal(messageId, "Коммерческое предложение", CreateAttachment());

        EmailReceivedConsumer consumer = CreateConsumer();

        // Act
        await consumer.Consume(CreateConsumeContext(message).Object);

        // Assert
        VerifyAttachmentNeverSaved();

        EmailEntity entity = await _dbContext.Emails.SingleAsync();
        Assert.Equal(EmailStatus.Failed, entity.Status);

        VerifyAutoReplyPublished(messageId, ContractorAddress, ReasonProcurementNotFound);
    }

    /// <summary>
    /// Сценарий 3 (отклик после дедлайна): закупка существует, но срок подачи заявок истёк.
    /// Письмо сохраняется со статусом <c>Error</c>, файлы не сохраняются,
    /// публикуется <see cref="AutoReplyRequired"/> с причиной «Срок истек» (ТЗ §3.2.2).
    /// </summary>
    [Fact]
    public async Task Consume_ProposalAfterDeadline_StoresErrorAndPublishesAutoReply()
    {
        // Arrange: срок подачи заявок — вчера.
        DateOnly expiredDeadline = DateOnly.FromDateTime(UtcNow.AddDays(-1));
        await SeedProcurementAsync(ProcurementNumber, expiredDeadline);

        Guid messageId = Guid.NewGuid();
        EmailReceived message = CreateProposal(
            messageId,
            $"Предложение по закупке {ProcurementNumber}",
            CreateAttachment("proposal.pdf", "Коммерческое предложение"));

        EmailReceivedConsumer consumer = CreateConsumer();

        // Act
        await consumer.Consume(CreateConsumeContext(message).Object);

        // Assert: файлы не сохранены, письмо в статусе Error, опубликован автоответ «Срок истек».
        VerifyAttachmentNeverSaved();

        EmailEntity entity = await _dbContext.Emails.SingleAsync();
        Assert.Equal(EmailStatus.Failed, entity.Status);

        VerifyAutoReplyPublished(messageId, ContractorAddress, ReasonDeadlineExpired);
    }

    /// <summary>
    /// Симуляция нескольких дней через <see cref="FakeTimeProvider"/>: пока срок не истёк,
    /// отклик принимается (<c>Processed</c>, метки времени — по виртуальным часам);
    /// после сдвига времени за дедлайн новый отклик отклоняется с автоответом «Срок истек».
    /// </summary>
    [Fact]
    public async Task Consume_FakeTimeProviderAdvancedPastDeadline_RejectsProposal()
    {
        // Arrange: срок подачи заявок — завтра по «виртуальным» часам.
        DateOnly activeDeadline = DateOnly.FromDateTime(UtcNow.AddDays(1));
        await SeedProcurementAsync(ProcurementNumber, activeDeadline);

        Guid firstMessageId = Guid.NewGuid();
        EmailReceived firstProposal = CreateProposal(
            firstMessageId,
            $"Предложение по закупке {ProcurementNumber}",
            CreateAttachment("proposal.pdf", "Коммерческое предложение"));

        // Act 1: отклик до дедлайна.
        await CreateConsumer().Consume(CreateConsumeContext(firstProposal).Object);

        // Assert 1: письмо обработано, метки времени равны виртуальному «сейчас».
        EmailEntity firstEntity = await _dbContext.Emails.SingleAsync();
        Assert.Equal(EmailStatus.Processed, firstEntity.Status);
        Assert.Equal(UtcNow, firstEntity.ProcessedAt);

        AttachmentEntity savedAttachment = await _dbContext.Attachments.SingleAsync();
        Assert.Equal(UtcNow, savedAttachment.SavedAt);

        // Act 2: сдвигаем время на три дня вперёд — дедлайн становится просроченным.
        _timeProvider.Advance(TimeSpan.FromDays(3));

        Guid secondMessageId = Guid.NewGuid();
        EmailReceived secondProposal = CreateProposal(
            secondMessageId,
            $"Предложение по закупке {ProcurementNumber}",
            CreateAttachment("proposal.pdf", "Коммерческое предложение"));

        await CreateConsumer().Consume(CreateConsumeContext(secondProposal).Object);

        // Assert 2: отклик отклонён, файлы не сохранялись, опубликован автоответ «Срок истек».
        EmailEntity secondEntity = await _dbContext.Emails.SingleAsync(entity => entity.MessageId == secondMessageId);
        Assert.Equal(EmailStatus.Failed, secondEntity.Status);

        VerifyAutoReplyPublished(secondMessageId, ContractorAddress, ReasonDeadlineExpired);
    }

    /// <summary>
    /// Сценарий 4 (успешный отклик): закупка существует и срок подачи заявок не истёк.
    /// Вложения сохраняются в папку контрагента, письмо получает статус <c>Processed</c>,
    /// автоответ не публикуется (ТЗ §3.2.2).
    /// </summary>
    [Fact]
    public async Task Consume_ProposalBeforeDeadline_SavesContractorAttachmentAndStoresProcessedRecord()
    {
        // Arrange: срок подачи заявок — через неделю.
        DateOnly activeDeadline = DateOnly.FromDateTime(UtcNow.AddDays(7));
        await SeedProcurementAsync(ProcurementNumber, activeDeadline);

        Guid messageId = Guid.NewGuid();
        EmailAttachment attachment = CreateAttachment("proposal.pdf", "Коммерческое предложение");
        EmailReceived message = CreateProposal(messageId, $"Предложение по закупке {ProcurementNumber}", attachment);

        EmailReceivedConsumer consumer = CreateConsumer();

        // Act
        await consumer.Consume(CreateConsumeContext(message).Object);

        // Assert: вложение сохранено в папку контрагента, парсер PDF не вызывался (это не объявление).
        _fileStorageMock.Verify(
            service => service.SaveAttachmentAsync(
                It.Is<string>(number => number == ProcurementNumber),
                It.Is<string>(contractor => contractor == ContractorDomain),
                It.Is<bool>(isRebooking => !isRebooking),
                It.IsAny<Stream>(),
                It.Is<string>(fileName => fileName == attachment.Name),
                It.IsAny<CancellationToken>()),
            Times.Once);

        _pdfParserMock.Verify(
            parser => parser.ParseAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()),
            Times.Never);

        // Assert: письмо в статусе Processed, автоответ не публикуется.
        EmailEntity entity = await _dbContext.Emails.SingleAsync();
        Assert.Equal(messageId, entity.MessageId);
        Assert.Equal(EmailStatus.Processed, entity.Status);
        Assert.Equal(EmailClassification.Proposal, entity.Classification);

        // Assert: метаданные вложения сохранены и привязаны к контрагенту (ТЗ §8).
        AttachmentEntity savedAttachment = await _dbContext.Attachments.SingleAsync();
        Assert.Equal(messageId, savedAttachment.MessageId);
        Assert.Equal(attachment.Name, savedAttachment.FileName);
        Assert.Equal(ContractorDomain, savedAttachment.Contractor);

        VerifyAutoReplyNeverPublished();
    }

    /// <summary>
    /// Маршрутизация оригинала отклика (ТЗ §3.3.4): после успешной обработки письмо
    /// контрагента перемещается в папку «Обработано (Контрагенты)».
    /// </summary>
    [Fact]
    public async Task Consume_ProposalBeforeDeadline_MovesEmailToProcessedContractorsFolder()
    {
        // Arrange
        DateOnly activeDeadline = DateOnly.FromDateTime(UtcNow.AddDays(7));
        await SeedProcurementAsync(ProcurementNumber, activeDeadline);

        Guid messageId = Guid.NewGuid();
        EmailReceived message = CreateProposal(
            messageId,
            $"Предложение по закупке {ProcurementNumber}",
            CreateAttachment("proposal.pdf", "Коммерческое предложение"));

        EmailReceivedConsumer consumer = CreateConsumer();

        // Act
        await consumer.Consume(CreateConsumeContext(message).Object);

        // Assert: письмо перемещено в папку обработанных писем контрагентов.
        VerifyMovedToFolder(messageId, TestMailSettings.ProcessedContractorsFolder);

        EmailEntity entity = await _dbContext.Emails.SingleAsync();
        Assert.Equal(EmailStatus.Processed, entity.Status);
        Assert.Equal(EmailClassification.Proposal, entity.Classification);
    }

    /// <summary>
    /// Отклик по закупке в состоянии переторжки: файлы сохраняются с признаком <c>isRebooking = true</c>,
    /// чтобы вложения переторжки не смешивались с первичными (ТЗ §7.2).
    /// </summary>
    [Fact]
    public async Task Consume_ProposalForRebookingProcurement_PassesRebookingFlagToFileStorage()
    {
        // Arrange
        DateOnly activeDeadline = DateOnly.FromDateTime(UtcNow.AddDays(7));
        await SeedProcurementAsync(ProcurementNumber, activeDeadline, nameof(ProcurementType.Rebooking));

        Guid messageId = Guid.NewGuid();
        EmailReceived message = CreateProposal(
            messageId,
            $"Предложение по закупке {ProcurementNumber}",
            CreateAttachment());

        EmailReceivedConsumer consumer = CreateConsumer();

        // Act
        await consumer.Consume(CreateConsumeContext(message).Object);

        // Assert
        _fileStorageMock.Verify(
            service => service.SaveAttachmentAsync(
                It.Is<string>(number => number == ProcurementNumber),
                It.Is<string>(contractor => contractor == ContractorDomain),
                It.Is<bool>(isRebooking => isRebooking),
                It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Once);

        EmailEntity entity = await _dbContext.Emails.SingleAsync();
        Assert.Equal(EmailStatus.Processed, entity.Status);
    }

    /// <summary>
    /// Письмо без вложений не является ошибкой (ТЗ §7.3): файлы не сохраняются, автоответ не публикуется,
    /// статус остаётся <c>Processed</c>, классификация — <c>Other</c>, а оригинал перемещается
    /// в папку «Прочее» (ТЗ §3.2.4, §3.3.4).
    /// </summary>
    [Fact]
    public async Task Consume_ProposalWithoutAttachments_ClassifiedAsOtherAndMovedToOtherFolder()
    {
        // Arrange
        DateOnly activeDeadline = DateOnly.FromDateTime(UtcNow.AddDays(7));
        await SeedProcurementAsync(ProcurementNumber, activeDeadline);

        Guid messageId = Guid.NewGuid();
        EmailReceived message = CreateProposal(messageId, $"Предложение по закупке {ProcurementNumber}");

        EmailReceivedConsumer consumer = CreateConsumer();

        // Act
        await consumer.Consume(CreateConsumeContext(message).Object);

        // Assert: файлы не сохранены, автоответ не опубликован (письмо без вложений — не ошибка).
        VerifyAttachmentNeverSaved();
        VerifyAutoReplyNeverPublished();

        // Assert: статус Processed, но классификация «Прочее» и папка «Прочее».
        EmailEntity entity = await _dbContext.Emails.SingleAsync();
        Assert.Equal(EmailStatus.Processed, entity.Status);
        Assert.Equal(EmailClassification.Other, entity.Classification);

        VerifyMovedToFolder(messageId, TestMailSettings.OtherFolder);
    }

    /// <summary>
    /// Недействительный PDF объявления (<see cref="ParseStatus.InvalidDocument"/>): консьюмер выбрасывает
    /// <see cref="InvalidOperationException"/>, чтобы сообщение ушло в DLQ (ТЗ §4.2).
    /// В БД при этом ничего не записывается.
    /// </summary>
    [Fact]
    public async Task Consume_InvalidPdf_ThrowsInvalidOperationExceptionAndStoresNothing()
    {
        // Arrange
        SetupParserResult(ParseStatus.InvalidDocument);

        Guid messageId = Guid.NewGuid();
        EmailReceived message = CreateAnnouncement(messageId, $"Объявление закупки {ProcurementNumber}", CreateAttachment());

        EmailReceivedConsumer consumer = CreateConsumer();

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => consumer.Consume(CreateConsumeContext(message).Object));

        VerifyAttachmentNeverSaved();
        VerifyAutoReplyNeverPublished();
        Assert.Equal(0, await _dbContext.Emails.CountAsync());
        Assert.Equal(0, await _dbContext.Procurements.CountAsync());
    }

    /// <summary>
    /// Защита от петли автоответов: письмо от робота с заголовком <c>Auto-Submitted: auto-replied</c>
    /// полностью игнорируется — не сохраняется в БД, не публикует автоответ (ТЗ §3.1.3).
    /// </summary>
    [Fact]
    public async Task Consume_AutoReplyFromRobot_IsIgnoredWithoutProcessing()
    {
        // Arrange: отклик по существующей закупке, но с заголовком автоответа.
        Guid messageId = Guid.NewGuid();
        EmailReceived message = CreateProposal(
                messageId,
                $"Предложение по закупке {ProcurementNumber}",
                CreateAttachment("proposal.pdf", "Коммерческое предложение")) with
        {
            From = "noreply@romashka.ru",
            Headers = new() { { "Auto-Submitted", "auto-replied" } }
        };

        EmailReceivedConsumer consumer = CreateConsumer();

        // Act
        await consumer.Consume(CreateConsumeContext(message).Object);

        // Assert: письмо проигнорировано целиком — файлы не сохранены, в БД ничего не записано.
        VerifyAttachmentNeverSaved();
        VerifyAutoReplyNeverPublished();
        _pdfParserMock.Verify(
            parser => parser.ParseAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()),
            Times.Never);
        Assert.Equal(0, await _dbContext.Emails.CountAsync());
    }

    /// <summary>
    /// Заголовок <c>Auto-Submitted: no</c> означает письмо от человека, а не автоответ:
    /// такое письмо обрабатывается как обычно (ТЗ §3.1.3).
    /// </summary>
    [Fact]
    public async Task Consume_MessageWithAutoSubmittedNo_IsProcessedNormally()
    {
        // Arrange: объявление с заголовком Auto-Submitted: no.
        Guid messageId = Guid.NewGuid();
        EmailReceived message = CreateAnnouncement(
                messageId,
                $"Объявление закупки {ProcurementNumber}",
                CreateAttachment("documentation.pdf", "PDF-документация закупки")) with
        {
            Headers = new() { { "Auto-Submitted", "no" } }
        };

        EmailReceivedConsumer consumer = CreateConsumer();

        // Act
        await consumer.Consume(CreateConsumeContext(message).Object);

        // Assert: письмо обработано, сохранено со статусом Processed.
        EmailEntity entity = await _dbContext.Emails.SingleAsync();
        Assert.Equal(EmailStatus.Processed, entity.Status);
        VerifyAutoReplyNeverPublished();
    }

    /// <summary>
    /// Инструкция маршрутизации «КИМ» (ТЗ §3.2.4): письмо, в теме или теле которого есть литерал «КИМ»,
    /// не обрабатывается как закупка, сохраняется со статусом <c>Ignored</c> и классификацией <c>Instruction</c>,
    /// закупка не создаётся, вложения не сохраняются, вызывается <see cref="IMailRouter.MoveToFolderAsync"/>.
    /// </summary>
    [Fact]
    public async Task Consume_KimInstruction_IsIgnoredAndMovedToKimFolder()
    {
        // Arrange: письмо с «КИМ» в теле (MatchField = Both), с PDF-вложением и номером закупки в теме —
        // без инструкции маршрутизации оно было бы обработано как объявление закупки.
        Guid messageId = Guid.NewGuid();
        EmailReceived message = CreateAnnouncement(
                messageId,
                $"Объявление закупки {ProcurementNumber}",
                CreateAttachment("documentation.pdf", "PDF-документация закупки")) with
        {
            Body = "Просьба передать письмо в отдел КИМ."
        };

        EmailReceivedConsumer consumer = CreateConsumer();

        // Act
        await consumer.Consume(CreateConsumeContext(message).Object);

        // Assert: письмо перемещено в папку «КИМ».
        _mailRouterMock.Verify(
            router => router.MoveToFolderAsync(
                It.Is<Guid>(id => id == messageId),
                It.Is<string>(folder => folder == "КИМ"),
                It.IsAny<CancellationToken>()),
            Times.Once);

        // Assert: письмо сохранено как Ignored/Instruction, закупка не создана, вложения/автоответ не сохранены.
        EmailEntity entity = await _dbContext.Emails.SingleAsync();
        Assert.Equal(EmailStatus.Ignored, entity.Status);
        Assert.Equal(EmailClassification.Instruction, entity.Classification);

        Assert.Equal(0, await _dbContext.Procurements.CountAsync());
        Assert.Equal(0, await _dbContext.Attachments.CountAsync());
        VerifyAttachmentNeverSaved();
        VerifyAutoReplyNeverPublished();
    }
}
