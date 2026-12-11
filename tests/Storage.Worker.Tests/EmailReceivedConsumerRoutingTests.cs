using System.Text;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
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
/// Тесты маршрутизации писем по инструкциям (ТЗ §3.2.4) на уровне
/// <see cref="EmailReceivedConsumer.Consume"/>: проверяются поля поиска (Subject/Body/Both),
/// регистронезависимость, порядок инструкций и отсутствие побочных эффектов при совпадении.
/// </summary>
public sealed class EmailReceivedConsumerRoutingTests : IDisposable
{
    /// <summary>
    /// Номер закупки из темы письма: без инструкции маршрутизации письмо было бы обработано как закупка.
    /// </summary>
    private const string ProcurementNumber = "ЗК-2024-00123";

    /// <summary>
    /// Домашний домен: письма с него считаются объявлениями закупок (ТЗ §3.2.1).
    /// </summary>
    private const string HomeDomain = "home-domain.local";

    /// <summary>
    /// Адрес отправителя с домашнего домена.
    /// </summary>
    private const string HomeSenderAddress = "ivanov@home-domain.local";

    /// <summary>
    /// Имя целевой папки инструкции «КИМ».
    /// </summary>
    private const string KimFolder = "КИМ";

    /// <summary>
    /// Имя целевой папки инструкции «[АРХИВ]».
    /// </summary>
    private const string ArchiveFolder = "Архив";

    /// <summary>
    /// Литерал инструкции «КИМ».
    /// </summary>
    private const string KimLiteral = "КИМ";

    /// <summary>
    /// Литерал инструкции «[АРХИВ]».
    /// </summary>
    private const string ArchiveLiteral = "[АРХИВ]";

    /// <summary>
    /// Путь, который возвращает мок файлового хранилища.
    /// </summary>
    private const string SavedPath = "2024/ЗК-2024-00123/romashka.ru/proposal.pdf";

    /// <summary>
    /// Контекст БД EF Core InMemory, уникальная база для каждого экземпляра теста.
    /// </summary>
    private readonly ProcurementDbContext _dbContext;

    /// <summary>
    /// Мок файлового хранилища: при совпадении инструкции не должен вызываться.
    /// </summary>
    private readonly Mock<IFileStorageService> _fileStorageMock = new();

    /// <summary>
    /// Мок парсера PDF: настроен на успех, чтобы отличать маршрутизацию от обычной обработки.
    /// </summary>
    private readonly Mock<IPdfParserService> _pdfParserMock = new();

    /// <summary>
    /// Мок публикации событий: при совпадении инструкции события не публикуются.
    /// </summary>
    private readonly Mock<IPublishEndpoint> _publishEndpointMock = new();

    /// <summary>
    /// Мок маршрутизатора писем: фиксирует перемещение в целевую папку.
    /// </summary>
    private readonly Mock<IMailRouter> _mailRouterMock = new();

    /// <summary>
    /// Мок логгера консьюмера (заглушка, чтобы не писать в консоль).
    /// </summary>
    private readonly Mock<ILogger<EmailReceivedConsumer>> _loggerMock = new();

    /// <summary>
    /// Виртуальное время теста: передаётся в консьюмер вместо системных часов.
    /// </summary>
    private readonly FakeTimeProvider _timeProvider = new();

    /// <summary>
    /// Текущее время UTC по виртуальным часам теста.
    /// </summary>
    private DateTime UtcNow => _timeProvider.GetUtcNow().UtcDateTime;

    /// <summary>
    /// Создаёт изолированный InMemory-контекст БД и настраивает моки по умолчанию:
    /// парсер PDF успешно извлекает данные, хранилище возвращает путь, публикация успешна.
    /// </summary>
    public EmailReceivedConsumerRoutingTests()
    {
        DbContextOptions<ProcurementDbContext> options = new DbContextOptionsBuilder<ProcurementDbContext>()
            .UseInMemoryDatabase($"EmailReceivedConsumerRoutingTests_{Guid.NewGuid():N}")
            .Options;

        _dbContext = new ProcurementDbContext(options);

        _pdfParserMock
            .Setup(parser => parser.ParseAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ParseResult.Success(new ProcurementData
            {
                Number = ProcurementNumber,
                Responsible = "Иванов И.И.",
                Deadline = new DateOnly(2024, 12, 1),
                Type = ProcurementType.Primary
            }));

        _fileStorageMock
            .Setup(service => service.SaveAttachmentAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>(),
                It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SavedPath);

        // Консьюмер публикует события через generic-перегрузку Publish<T>(T, CancellationToken).
        _publishEndpointMock
            .Setup(endpoint => endpoint.Publish(It.IsAny<AutoReplyRequired>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _publishEndpointMock
            .Setup(endpoint => endpoint.Publish(It.IsAny<ProcurementAnnounced>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _mailRouterMock
            .Setup(router => router.MoveToFolderAsync(
                It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
    }

    /// <summary>
    /// Освобождает контекст БД после теста.
    /// </summary>
    public void Dispose() => _dbContext.Dispose();

    /// <summary>
    /// Создаёт тестируемый консьюмер с заданным списком инструкций маршрутизации.
    /// </summary>
    /// <param name="instructions">Инструкции маршрутизации (проверяются по порядку).</param>
    /// <returns>Экземпляр <see cref="EmailReceivedConsumer"/>.</returns>
    private EmailReceivedConsumer CreateConsumer(params RoutingInstruction[] instructions) =>
        new(
            _loggerMock.Object,
            _dbContext,
            _fileStorageMock.Object,
            _pdfParserMock.Object,
            Options.Create(new MailSettings
            {
                HomeDomain = HomeDomain,
                AutoReplyHeaderNames = ["Auto-Submitted", "X-Autoreply", "X-Auto-Response-Suppress"],
                ProcessedHomeDomainFolder = "Обработано (Домашний домен)",
                ProcessedContractorsFolder = "Обработано (Контрагенты)",
                OtherFolder = "Прочее",
                ErrorsHomeDomainFolder = "Ошибки (Домашний домен)",
                ErrorsContractorsFolder = "Ошибки (Контрагенты)"
            }),
            Options.Create(new ProcurementSettings
            {
                NumberRegex = @"\b[А-ЯA-Z]{2,4}-\d{4}-\d{3,6}\b",
                NumberSources = ["Subject", "Pdf"],
                RebookingKeyword = "Переторжка"
            }),
            _publishEndpointMock.Object,
            Options.Create(new RoutingSettings { Instructions = [.. instructions] }),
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
    /// Создаёт письмо-объявление от домашнего домена с PDF-вложением.
    /// </summary>
    /// <param name="messageId">Идентификатор письма.</param>
    /// <param name="subject">Тема письма.</param>
    /// <param name="body">Тело письма.</param>
    /// <returns>Событие с данными письма.</returns>
    private static EmailReceived CreateAnnouncement(Guid messageId, string subject, string body) => new()
    {
        MessageId = messageId,
        From = HomeSenderAddress,
        Subject = subject,
        Body = body,
        ReceivedAt = new DateTime(2024, 5, 20, 10, 15, 0, DateTimeKind.Utc),
        Headers = new() { { "Auto-Submitted", "no" } },
        Attachments = [CreateAttachment()]
    };

    /// <summary>
    /// Создаёт тестовое PDF-вложение.
    /// </summary>
    /// <returns>Вложение письма.</returns>
    private static EmailAttachment CreateAttachment()
    {
        byte[] content = Encoding.UTF8.GetBytes("PDF-содержимое");

        return new EmailAttachment
        {
            Name = "documentation.pdf",
            ContentType = "application/pdf",
            SizeBytes = content.Length,
            Content = content
        };
    }

    /// <summary>
    /// Проверяет, что вложения не сохранялись в файловое хранилище.
    /// </summary>
    private void VerifyAttachmentsNeverSaved() =>
        _fileStorageMock.Verify(
            service => service.SaveAttachmentAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>(),
                It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);

    /// <summary>
    /// Проверяет, что события закупки и автоответа не публиковались.
    /// </summary>
    private void VerifyEventsNeverPublished()
    {
        _publishEndpointMock.Verify(
            endpoint => endpoint.Publish(It.IsAny<ProcurementAnnounced>(), It.IsAny<CancellationToken>()),
            Times.Never);

        _publishEndpointMock.Verify(
            endpoint => endpoint.Publish(It.IsAny<AutoReplyRequired>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Проверяет, что письмо перемещено ровно один раз в указанную папку.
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
    /// Инструкция с полем <c>Subject</c> срабатывает, когда литерал есть в теме письма.
    /// </summary>
    [Fact]
    public async Task Consume_InstructionMatchFieldSubject_MovesToFolder()
    {
        // Arrange
        Guid messageId = Guid.NewGuid();
        EmailReceived message = CreateAnnouncement(
            messageId,
            $"Объявление закупки {ProcurementNumber} {ArchiveLiteral}",
            "Тело без инструкции.");

        EmailReceivedConsumer consumer = CreateConsumer(new RoutingInstruction
        {
            Name = ArchiveFolder,
            MatchField = "Subject",
            MatchText = ArchiveLiteral,
            Action = "MoveToFolder",
            Folder = ArchiveFolder
        });

        // Act
        await consumer.Consume(CreateConsumeContext(message).Object);

        // Assert
        VerifyMovedToFolder(messageId, ArchiveFolder);

        EmailEntity entity = await _dbContext.Emails.SingleAsync();
        Assert.Equal(EmailStatus.Ignored, entity.Status);
        Assert.Equal(EmailClassification.Instruction, entity.Classification);
    }

    /// <summary>
    /// Инструкция с полем <c>Body</c> срабатывает, когда литерал есть только в теле письма.
    /// </summary>
    [Fact]
    public async Task Consume_InstructionMatchFieldBody_MovesToFolder()
    {
        // Arrange
        Guid messageId = Guid.NewGuid();
        EmailReceived message = CreateAnnouncement(
            messageId,
            $"Объявление закупки {ProcurementNumber}",
            $"Просьба передать письмо в отдел {KimLiteral}.");

        EmailReceivedConsumer consumer = CreateConsumer(new RoutingInstruction
        {
            Name = KimLiteral,
            MatchField = "Body",
            MatchText = KimLiteral,
            Action = "MoveToFolder",
            Folder = KimFolder
        });

        // Act
        await consumer.Consume(CreateConsumeContext(message).Object);

        // Assert
        VerifyMovedToFolder(messageId, KimFolder);
    }

    /// <summary>
    /// Инструкция с полем <c>Both</c> срабатывает при совпадении литерала в теме или в теле письма.
    /// </summary>
    /// <param name="matchInSubject">Признак: литерал находится в теме (иначе — в теле).</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Consume_InstructionMatchFieldBoth_MatchesSubjectOrBody(bool matchInSubject)
    {
        // Arrange
        Guid messageId = Guid.NewGuid();
        string subject = matchInSubject
            ? $"Объявление закупки {ProcurementNumber} {KimLiteral}"
            : $"Объявление закупки {ProcurementNumber}";
        string body = matchInSubject ? "Тело без инструкции." : $"Просьба передать в отдел {KimLiteral}.";

        EmailReceived message = CreateAnnouncement(messageId, subject, body);

        EmailReceivedConsumer consumer = CreateConsumer(new RoutingInstruction
        {
            Name = KimLiteral,
            MatchField = "Both",
            MatchText = KimLiteral,
            Action = "MoveToFolder",
            Folder = KimFolder
        });

        // Act
        await consumer.Consume(CreateConsumeContext(message).Object);

        // Assert
        VerifyMovedToFolder(messageId, KimFolder);
    }

    /// <summary>
    /// Совпадение инструкции не зависит от регистра: сравниваются и значение поля,
    /// и литерал в нижнем/верхнем регистре.
    /// </summary>
    [Fact]
    public async Task Consume_InstructionMatchTextCaseInsensitive_Matches()
    {
        // Arrange
        Guid messageId = Guid.NewGuid();
        EmailReceived message = CreateAnnouncement(
            messageId,
            $"Объявление закупки {ProcurementNumber} [архив]",
            "Тело без инструкции.");

        EmailReceivedConsumer consumer = CreateConsumer(new RoutingInstruction
        {
            Name = ArchiveFolder,
            MatchField = "SUBJECT",
            MatchText = "[АрХиВ]",
            Action = "MoveToFolder",
            Folder = ArchiveFolder
        });

        // Act
        await consumer.Consume(CreateConsumeContext(message).Object);

        // Assert
        VerifyMovedToFolder(messageId, ArchiveFolder);
    }

    /// <summary>
    /// Порядок инструкций важен: применяется первая совпавшая, вторая — игнорируется.
    /// </summary>
    [Fact]
    public async Task Consume_MultipleInstructionsMatch_AppliesFirstDeclaredInstruction()
    {
        // Arrange
        Guid messageId = Guid.NewGuid();
        EmailReceived message = CreateAnnouncement(
            messageId,
            $"Объявление закупки {ProcurementNumber} {KimLiteral}",
            $"Просьба передать в отдел {KimLiteral}.");

        EmailReceivedConsumer consumer = CreateConsumer(
            new RoutingInstruction
            {
                Name = KimLiteral,
                MatchField = "Both",
                MatchText = KimLiteral,
                Action = "MoveToFolder",
                Folder = KimFolder
            },
            new RoutingInstruction
            {
                Name = ArchiveFolder,
                MatchField = "Both",
                MatchText = KimLiteral,
                Action = "MoveToFolder",
                Folder = ArchiveFolder
            });

        // Act
        await consumer.Consume(CreateConsumeContext(message).Object);

        // Assert
        VerifyMovedToFolder(messageId, KimFolder);

        _mailRouterMock.Verify(
            router => router.MoveToFolderAsync(
                It.IsAny<Guid>(),
                It.Is<string>(name => name == ArchiveFolder),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// При совпадении инструкции письмо не обрабатывается как закупка: вложения не сохраняются,
    /// закупка не создаётся, события не публикуются (ТЗ §3.2.4).
    /// </summary>
    [Fact]
    public async Task Consume_InstructionMatched_DoesNotSaveAttachmentsOrPublishEvents()
    {
        // Arrange
        Guid messageId = Guid.NewGuid();
        EmailReceived message = CreateAnnouncement(
            messageId,
            $"Объявление закупки {ProcurementNumber} {ArchiveLiteral}",
            "Тело без инструкции.");

        EmailReceivedConsumer consumer = CreateConsumer(new RoutingInstruction
        {
            Name = ArchiveFolder,
            MatchField = "Subject",
            MatchText = ArchiveLiteral,
            Action = "MoveToFolder",
            Folder = ArchiveFolder
        });

        // Act
        await consumer.Consume(CreateConsumeContext(message).Object);

        // Assert
        VerifyAttachmentsNeverSaved();
        VerifyEventsNeverPublished();

        Assert.Equal(0, await _dbContext.Attachments.CountAsync());
        Assert.Equal(0, await _dbContext.Procurements.CountAsync());

        _pdfParserMock.Verify(
            parser => parser.ParseAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Идемпотентность для инструкций: если <c>MessageId</c> уже обработан, повторного сохранения
    /// и повторного перемещения не происходит (ТЗ §4.1, §7.4).
    /// </summary>
    [Fact]
    public async Task Consume_InstructionAlreadyProcessed_SkipsRoutingAndMove()
    {
        // Arrange
        Guid messageId = Guid.NewGuid();

        _dbContext.Emails.Add(new EmailEntity
        {
            MessageId = messageId,
            FromAddress = HomeSenderAddress,
            Subject = $"Объявление закупки {ProcurementNumber} {ArchiveLiteral}",
            ReceivedAt = UtcNow.AddMinutes(-5),
            Status = EmailStatus.Ignored,
            Classification = EmailClassification.Instruction
        });
        await _dbContext.SaveChangesAsync();

        EmailReceived message = CreateAnnouncement(
            messageId,
            $"Объявление закупки {ProcurementNumber} {ArchiveLiteral}",
            "Тело без инструкции.");

        EmailReceivedConsumer consumer = CreateConsumer(new RoutingInstruction
        {
            Name = ArchiveFolder,
            MatchField = "Subject",
            MatchText = ArchiveLiteral,
            Action = "MoveToFolder",
            Folder = ArchiveFolder
        });

        // Act
        await consumer.Consume(CreateConsumeContext(message).Object);

        // Assert
        _mailRouterMock.Verify(
            router => router.MoveToFolderAsync(
                It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);

        Assert.Equal(1, await _dbContext.Emails.CountAsync());
        VerifyAttachmentsNeverSaved();
    }
}
