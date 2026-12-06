using System.Text;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Procurement.Shared.Messages;
using Procurement.Shared.Models;
using Storage.Worker.Consumers;
using Storage.Worker.Data;
using Storage.Worker.Data.Entities;
using Storage.Worker.Models;
using Storage.Worker.Services;

namespace Storage.Worker.Tests;

/// <summary>
/// Набор юнит-тестов для <see cref="EmailReceivedConsumer"/>.
/// Проверяет успешную обработку, идемпотентность по <c>MessageId</c>, извлечение данных закупки
/// из PDF (ТЗ §3.2.1), сохранение закупки в БД (ТЗ §8), обновление записи при переторжке (ТЗ §7.1),
/// а также обработку писем без номера закупки и без вложений (ТЗ §4.1, §4.2, §7.3, §7.4).
/// </summary>
public sealed class EmailReceivedConsumerTests : IDisposable
{
    /// <summary>
    /// Номер закупки, корректно извлекаемый из темы письма по regex из ТЗ (§6).
    /// </summary>
    private const string ProcurementNumber = "ЗК-2024-00123";

    /// <summary>
    /// Адрес отправителя-контрагента.
    /// </summary>
    private const string SenderAddress = "contractor@romashka.ru";

    /// <summary>
    /// Домен контрагента, который консьюмер извлекает из адреса отправителя.
    /// </summary>
    private const string ContractorDomain = "romashka.ru";

    /// <summary>
    /// Статус успешно обработанного письма.
    /// </summary>
    private const string StatusProcessed = "Processed";

    /// <summary>
    /// Статус письма, для которого не найден номер закупки.
    /// </summary>
    private const string StatusError = "Error";

    /// <summary>
    /// ФИО ответственного за закупку, которое «извлекает» мок парсера PDF.
    /// </summary>
    private const string Responsible = "Иванов И.И.";

    /// <summary>
    /// Путь, который возвращает мок файлового хранилища при сохранении вложения.
    /// </summary>
    private const string SavedPath = "2024/ЗК-2024-00123/romashka.ru/proposal.pdf";

    /// <summary>
    /// Контекст БД EF Core InMemory, уникальная база для каждого экземпляра теста.
    /// </summary>
    private readonly StorageDbContext _dbContext;

    /// <summary>
    /// Мок сервиса файлового хранилища.
    /// </summary>
    private readonly Mock<IFileStorageService> _fileStorageMock = new();

    /// <summary>
    /// Мок сервиса извлечения данных закупки из PDF.
    /// </summary>
    private readonly Mock<IPdfParserService> _pdfParserMock = new();

    /// <summary>
    /// Создаёт изолированный InMemory-контекст БД для теста и настраивает мок парсера PDF
    /// на успешное извлечение данных закупки по умолчанию.
    /// </summary>
    public EmailReceivedConsumerTests()
    {
        var options = new DbContextOptionsBuilder<StorageDbContext>()
            .UseInMemoryDatabase($"EmailReceivedConsumerTests_{Guid.NewGuid():N}")
            .Options;

        _dbContext = new StorageDbContext(options);

        SetupParserResult(ParseStatus.Success);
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
    /// Создаёт тестируемый консьюмер с InMemory-контекстом БД, моками файлового хранилища
    /// и парсера PDF, а также <see cref="NullLogger{T}"/> (реальный логгер в юнит-тестах не нужен).
    /// </summary>
    /// <returns>Экземпляр <see cref="EmailReceivedConsumer"/>.</returns>
    private EmailReceivedConsumer CreateConsumer() =>
        new(NullLogger<EmailReceivedConsumer>.Instance, _dbContext, _fileStorageMock.Object, _pdfParserMock.Object);

    /// <summary>
    /// Создаёт мок <see cref="ConsumeContext{T}"/> для переданного сообщения.
    /// </summary>
    /// <typeparam name="T">Тип сообщения.</typeparam>
    /// <param name="message">Сообщение, которое вернёт <c>context.Message</c>.</param>
    /// <returns>Настроенный мок контекста MassTransit.</returns>
    private static Mock<ConsumeContext<T>> CreateConsumeContext<T>(T message)
        where T : class
    {
        var contextMock = new Mock<ConsumeContext<T>>();
        contextMock.SetupGet(context => context.Message).Returns(message);
        contextMock.SetupGet(context => context.CancellationToken).Returns(CancellationToken.None);
        return contextMock;
    }

    /// <summary>
    /// Создаёт тестовое событие <see cref="EmailReceived"/>.
    /// </summary>
    /// <param name="messageId">Идентификатор письма.</param>
    /// <param name="subject">Тема письма.</param>
    /// <param name="attachments">Вложения письма.</param>
    /// <returns>Событие с данными письма.</returns>
    private static EmailReceived CreateMessage(Guid messageId, string subject, params EmailAttachment[] attachments) => new()
    {
        MessageId = messageId,
        From = SenderAddress,
        Subject = subject,
        ReceivedAt = new DateTime(2024, 5, 20, 10, 15, 0, DateTimeKind.Utc),
        Attachments = [.. attachments]
    };

    /// <summary>
    /// Создаёт тестовое вложение с текстовым содержимым.
    /// </summary>
    /// <param name="name">Имя файла.</param>
    /// <param name="content">Текстовое содержимое файла.</param>
    /// <returns>Вложение письма.</returns>
    private static EmailAttachment CreateAttachment(string name = "proposal.pdf", string content = "PDF-содержимое")
    {
        byte[] bytes = Encoding.UTF8.GetBytes(content);
        return new EmailAttachment
        {
            Name = name,
            ContentType = "application/pdf",
            SizeBytes = bytes.Length,
            Content = bytes
        };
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
    /// Успешная обработка: номер закупки есть и есть вложения.
    /// Ожидается вызов <see cref="IFileStorageService.SaveAttachmentAsync"/> и запись в БД со статусом <c>Processed</c>.
    /// </summary>
    [Fact]
    public async Task Consume_ValidNumberWithAttachments_SavesAttachmentAndStoresProcessedRecord()
    {
        // Arrange
        Guid messageId = Guid.NewGuid();
        EmailAttachment attachment = CreateAttachment("proposal.pdf", "PDF-содержимое предложения");
        EmailReceived message = CreateMessage(messageId, $"Объявление закупки {ProcurementNumber}", attachment);

        byte[]? savedContent = null;
        _fileStorageMock
            .Setup(service => service.SaveAttachmentAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>(),
                It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback((string _, string _, bool _, Stream stream, string _, CancellationToken _) =>
            {
                // Запоминаем содержимое, переданное в файловое хранилище, чтобы проверить корректность вложения.
                using var copy = new MemoryStream();
                stream.CopyTo(copy);
                savedContent = copy.ToArray();
            })
            .ReturnsAsync(SavedPath);

        EmailReceivedConsumer consumer = CreateConsumer();
        Mock<ConsumeContext<EmailReceived>> contextMock = CreateConsumeContext(message);

        // Act
        await consumer.Consume(contextMock.Object);

        // Assert: вложение сохранено ровно один раз с корректными параметрами пути.
        _fileStorageMock.Verify(
            service => service.SaveAttachmentAsync(
                It.Is<string>(number => number == ProcurementNumber),
                It.Is<string>(contractor => contractor == ContractorDomain),
                It.Is<bool>(isRebooking => !isRebooking),
                It.IsAny<Stream>(),
                It.Is<string>(fileName => fileName == attachment.Name),
                It.IsAny<CancellationToken>()),
            Times.Once);

        Assert.NotNull(savedContent);
        Assert.Equal(attachment.Content, savedContent);

        // Assert: в БД одна запись со статусом Processed и корректными данными письма.
        EmailEntity entity = await _dbContext.Emails.SingleAsync();
        Assert.Equal(messageId, entity.MessageId);
        Assert.Equal(SenderAddress, entity.FromAddress);
        Assert.Equal(message.Subject, entity.Subject);
        Assert.Equal(StatusProcessed, entity.Status);

        // Assert: парсер PDF вызван с содержимым PDF-вложения.
        _pdfParserMock.Verify(
            parser => parser.ParseAsync(
                It.Is<byte[]>(content => content.SequenceEqual(attachment.Content)),
                It.IsAny<CancellationToken>()),
            Times.Once);

        // Assert: данные закупки сохранены в таблицу procurements (ТЗ §8).
        ProcurementEntity procurement = await _dbContext.Procurements.SingleAsync();
        Assert.Equal(ProcurementNumber, procurement.Number);
        Assert.Equal(nameof(ProcurementType.Primary), procurement.Type);
        Assert.Equal(Responsible, procurement.Responsible);
        Assert.Equal(new DateOnly(2024, 12, 1), procurement.Deadline);
        Assert.Equal("Open", procurement.State);
    }

    /// <summary>
    /// Идемпотентность: если <c>MessageId</c> уже есть в БД, консьюмер выходит без сохранения
    /// вложений и без создания дубликата записи (ТЗ §4.1, §7.4).
    /// </summary>
    [Fact]
    public async Task Consume_DuplicateMessageId_ReturnsWithoutSavingAttachmentOrDuplicatingRecord()
    {
        // Arrange
        Guid messageId = Guid.NewGuid();
        const string existingStatus = "AlreadyProcessed";

        _dbContext.Emails.Add(new EmailEntity
        {
            MessageId = messageId,
            FromAddress = SenderAddress,
            Subject = $"Объявление закупки {ProcurementNumber}",
            ReceivedAt = DateTime.UtcNow.AddMinutes(-5),
            Status = existingStatus
        });
        await _dbContext.SaveChangesAsync();

        EmailReceived message = CreateMessage(
            messageId,
            $"Объявление закупки {ProcurementNumber}",
            CreateAttachment());

        EmailReceivedConsumer consumer = CreateConsumer();
        Mock<ConsumeContext<EmailReceived>> contextMock = CreateConsumeContext(message);

        // Act
        await consumer.Consume(contextMock.Object);

        // Assert: файлы не сохраняются, дубликат не создаётся, существующая запись не изменяется.
        VerifyAttachmentNeverSaved();
        Assert.Equal(1, await _dbContext.Emails.CountAsync());

        EmailEntity entity = await _dbContext.Emails.SingleAsync();
        Assert.Equal(existingStatus, entity.Status);
    }

    /// <summary>
    /// Ошибка (нет номера закупки): письмо сохраняется со статусом <c>Error</c>,
    /// вложения на диск НЕ сохраняются.
    /// </summary>
    [Fact]
    public async Task Consume_MissingProcurementNumber_StoresErrorRecordAndSkipsAttachments()
    {
        // Arrange
        Guid messageId = Guid.NewGuid();
        EmailReceived message = CreateMessage(
            messageId,
            "Письмо без номера закупки в теме",
            CreateAttachment());

        EmailReceivedConsumer consumer = CreateConsumer();
        Mock<ConsumeContext<EmailReceived>> contextMock = CreateConsumeContext(message);

        // Act
        await consumer.Consume(contextMock.Object);

        // Assert
        VerifyAttachmentNeverSaved();

        EmailEntity entity = await _dbContext.Emails.SingleAsync();
        Assert.Equal(messageId, entity.MessageId);
        Assert.Equal(StatusError, entity.Status);
    }

    /// <summary>
    /// Письмо с корректным номером закупки, но без вложений, — не ошибка (ТЗ §7.3):
    /// файлы не сохраняются, запись в БД получает статус <c>Processed</c>.
    /// </summary>
    [Fact]
    public async Task Consume_ValidNumberWithoutAttachments_StoresProcessedRecordAndSkipsFiles()
    {
        // Arrange
        Guid messageId = Guid.NewGuid();
        EmailReceived message = CreateMessage(messageId, $"Закупка {ProcurementNumber} без вложений");

        EmailReceivedConsumer consumer = CreateConsumer();
        Mock<ConsumeContext<EmailReceived>> contextMock = CreateConsumeContext(message);

        // Act
        await consumer.Consume(contextMock.Object);

        // Assert
        VerifyAttachmentNeverSaved();

        EmailEntity entity = await _dbContext.Emails.SingleAsync();
        Assert.Equal(messageId, entity.MessageId);
        Assert.Equal(StatusProcessed, entity.Status);
    }

    /// <summary>
    /// Переторжка: наличие ключевого слова «Переторжка» в теме передаётся в файловое хранилище
    /// как признак <c>isRebooking = true</c> (ТЗ §3.2.3, §7.2).
    /// </summary>
    [Fact]
    public async Task Consume_RebookingSubject_PassesRebookingFlagToFileStorage()
    {
        // Arrange
        Guid messageId = Guid.NewGuid();
        EmailAttachment attachment = CreateAttachment();
        EmailReceived message = CreateMessage(
            messageId,
            $"Переторжка по закупке {ProcurementNumber}",
            attachment);

        // Переторжка распознаётся и по тексту PDF-документа (ТЗ §3.2.1).
        SetupParserResult(ParseStatus.Success, ProcurementType.Rebooking);

        _fileStorageMock
            .Setup(service => service.SaveAttachmentAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>(),
                It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SavedPath);

        EmailReceivedConsumer consumer = CreateConsumer();
        Mock<ConsumeContext<EmailReceived>> contextMock = CreateConsumeContext(message);

        // Act
        await consumer.Consume(contextMock.Object);

        // Assert: вложение сохранено с флагом переторжки.
        _fileStorageMock.Verify(
            service => service.SaveAttachmentAsync(
                It.Is<string>(number => number == ProcurementNumber),
                It.IsAny<string>(),
                It.Is<bool>(isRebooking => isRebooking),
                It.IsAny<Stream>(),
                It.Is<string>(fileName => fileName == attachment.Name),
                It.IsAny<CancellationToken>()),
            Times.Once);

        EmailEntity entity = await _dbContext.Emails.SingleAsync();
        Assert.Equal(StatusProcessed, entity.Status);

        // Assert: закупка сохранена с типом Rebooking (ТЗ §3.2.1, §7.1).
        ProcurementEntity procurement = await _dbContext.Procurements.SingleAsync();
        Assert.Equal(ProcurementNumber, procurement.Number);
        Assert.Equal(nameof(ProcurementType.Rebooking), procurement.Type);
    }

    /// <summary>
    /// Переторжка уже известной закупки: запись в <c>procurements</c> не дублируется, а обновляется —
    /// меняются тип, ответственный и <c>UpdatedAt</c>, а <c>CreatedAt</c> остаётся прежним (ТЗ §7.1, §8).
    /// </summary>
    [Fact]
    public async Task Consume_RebookingForExistingProcurement_UpdatesRecordInsteadOfInserting()
    {
        // Arrange: закупка уже объявлена ранее как первичная.
        DateTime createdAt = DateTime.UtcNow.AddDays(-3);
        var existing = new ProcurementEntity
        {
            Number = ProcurementNumber,
            Type = nameof(ProcurementType.Primary),
            Responsible = "Петров П.П.",
            Deadline = new DateOnly(2024, 11, 1),
            State = "Open",
            CreatedAt = createdAt,
            UpdatedAt = createdAt
        };

        _dbContext.Procurements.Add(existing);
        await _dbContext.SaveChangesAsync();

        SetupParserResult(ParseStatus.Success, ProcurementType.Rebooking);

        _fileStorageMock
            .Setup(service => service.SaveAttachmentAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>(),
                It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SavedPath);

        Guid messageId = Guid.NewGuid();
        EmailReceived message = CreateMessage(
            messageId,
            $"Переторжка по закупке {ProcurementNumber}",
            CreateAttachment());

        EmailReceivedConsumer consumer = CreateConsumer();
        Mock<ConsumeContext<EmailReceived>> contextMock = CreateConsumeContext(message);

        // Act
        await consumer.Consume(contextMock.Object);

        // Assert: в таблице ровно одна запись закупки, обновлённая данными переторжки.
        ProcurementEntity procurement = await _dbContext.Procurements.SingleAsync();
        Assert.Equal(nameof(ProcurementType.Rebooking), procurement.Type);
        Assert.Equal(Responsible, procurement.Responsible);
        Assert.Equal(new DateOnly(2024, 12, 1), procurement.Deadline);
        Assert.Equal(createdAt, procurement.CreatedAt);
        Assert.True(procurement.UpdatedAt > createdAt);

        Assert.Equal(1, await _dbContext.Emails.CountAsync());
    }

    /// <summary>
    /// PDF прочитан, но обязательные поля не найдены (<see cref="ParseStatus.NoDataFound"/>):
    /// письмо сохраняется со статусом <c>Error</c>, закупка не создаётся, файлы на диск не сохраняются.
    /// </summary>
    [Fact]
    public async Task Consume_PdfWithoutProcurementData_StoresErrorRecordAndSkipsAttachments()
    {
        // Arrange
        SetupParserResult(ParseStatus.NoDataFound);

        Guid messageId = Guid.NewGuid();
        EmailReceived message = CreateMessage(
            messageId,
            $"Объявление закупки {ProcurementNumber}",
            CreateAttachment());

        EmailReceivedConsumer consumer = CreateConsumer();
        Mock<ConsumeContext<EmailReceived>> contextMock = CreateConsumeContext(message);

        // Act
        await consumer.Consume(contextMock.Object);

        // Assert
        VerifyAttachmentNeverSaved();
        Assert.Equal(0, await _dbContext.Procurements.CountAsync());

        EmailEntity entity = await _dbContext.Emails.SingleAsync();
        Assert.Equal(StatusError, entity.Status);
    }

    /// <summary>
    /// Недействительный PDF (<see cref="ParseStatus.InvalidDocument"/>): консьюмер выбрасывает
    /// <see cref="InvalidOperationException"/>, чтобы сообщение ушло в DLQ (ТЗ §4.2).
    /// В БД при этом ничего не записывается.
    /// </summary>
    [Fact]
    public async Task Consume_InvalidPdf_ThrowsInvalidOperationExceptionAndStoresNothing()
    {
        // Arrange
        SetupParserResult(ParseStatus.InvalidDocument);

        Guid messageId = Guid.NewGuid();
        EmailReceived message = CreateMessage(
            messageId,
            $"Объявление закупки {ProcurementNumber}",
            CreateAttachment());

        EmailReceivedConsumer consumer = CreateConsumer();
        Mock<ConsumeContext<EmailReceived>> contextMock = CreateConsumeContext(message);

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(() => consumer.Consume(contextMock.Object));

        VerifyAttachmentNeverSaved();
        Assert.Equal(0, await _dbContext.Emails.CountAsync());
        Assert.Equal(0, await _dbContext.Procurements.CountAsync());
    }
}
