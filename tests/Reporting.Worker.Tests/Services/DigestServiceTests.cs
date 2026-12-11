using System.Globalization;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Procurement.Data;
using Procurement.Data.Entities;
using Procurement.Shared.Messages;
using Procurement.Testing;
using Reporting.Worker.Configuration;
using Reporting.Worker.Services;

namespace Reporting.Worker.Tests.Services;

/// <summary>
/// Юнит-тесты <see cref="DigestService"/> на InMemory-провайдере: выборка завершённых закупок
/// в окне <c>WindowHours</c>, агрегация уникальных контрагентов, генерация PDF в
/// <c>{RootPath}/digests/{yyyy-MM-dd}.pdf</c> и публикация <see cref="DigestReady"/> (ТЗ §3.3.2, §3.3.3).
/// </summary>
public sealed class DigestServiceTests : IDisposable
{
    /// <summary>Получатель сводного письма из конфигурации.</summary>
    private const string Recipient = "ivanov@home-domain.local";

    /// <summary>Номер первичной закупки.</summary>
    private const string PrimaryNumber = "ЗК-2024-00123";

    /// <summary>Номер закупки-переторжки.</summary>
    private const string RebookingNumber = "ЗК-2024-00456";

    /// <summary>
    /// Настраивает QuestPDF до генерации PDF внутри тестируемого кода.
    /// </summary>
    static DigestServiceTests() => PdfTestHelper.EnsureConfigured();

    /// <summary>
    /// Фиксированное «текущее» время теста (UTC): дайджест формируется за 10.05.2026.
    /// </summary>
    private static readonly DateTimeOffset TestNow = new(2026, 5, 10, 20, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// Виртуальное время теста: позволяет сдвигать «сейчас» вперёд и проверять окно дайджеста.
    /// </summary>
    private readonly FakeTimeProvider _timeProvider = new(TestNow);

    /// <summary>
    /// Текущее время UTC по виртуальным часам теста.
    /// </summary>
    private DateTime UtcNow => _timeProvider.GetUtcNow().UtcDateTime;

    /// <summary>Временный каталог файлового хранилища, удаляемый после теста.</summary>
    private readonly TemporaryDirectory _storageDirectory = new("DigestServiceTests");

    /// <summary>Контекст БД EF Core InMemory, уникальная база для каждого теста.</summary>
    private readonly ProcurementDbContext _dbContext;

    /// <summary>Мок публикации событий шины.</summary>
    private readonly Mock<IPublishEndpoint> _publishEndpointMock = new();

    /// <summary>Сообщение, опубликованное сервисом (для проверки полей контракта).</summary>
    private DigestReady? _publishedMessage;

    /// <summary>
    /// Создаёт изолированный InMemory-контекст и настраивает мок публикации:
    /// сообщение <see cref="DigestReady"/> перехватывается в <see cref="_publishedMessage"/>.
    /// </summary>
    public DigestServiceTests()
    {
        DbContextOptions<ProcurementDbContext> options = new DbContextOptionsBuilder<ProcurementDbContext>()
            .UseInMemoryDatabase($"DigestServiceTests_{Guid.NewGuid():N}")
            .Options;

        _dbContext = new ProcurementDbContext(options);

        _publishEndpointMock
            .Setup(endpoint => endpoint.Publish(It.IsAny<DigestReady>(), It.IsAny<CancellationToken>()))
            .Callback<DigestReady, CancellationToken>((message, _) => _publishedMessage = message)
            .Returns(Task.CompletedTask);
    }

    /// <summary>
    /// Освобождает контекст БД и временный каталог.
    /// </summary>
    public void Dispose()
    {
        _dbContext.Dispose();
        _storageDirectory.Dispose();
    }

    /// <summary>
    /// Ожидаемый путь к PDF-дайджесту: <c>{RootPath}/digests/{yyyy-MM-dd}.pdf</c>.
    /// </summary>
    /// <returns>Полный путь к PDF-дайджесту за текущую дату (UTC).</returns>
    private string GetExpectedDigestPath() =>
        Path.Combine(
            _storageDirectory.Path,
            "digests",
            $"{DateOnly.FromDateTime(UtcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.pdf");

    /// <summary>
    /// Создаёт тестируемый сервис с заданными настройками.
    /// </summary>
    /// <param name="windowHours">Окно агрегации в часах.</param>
    /// <param name="withRecipients">Признак наличия получателей в конфигурации.</param>
    /// <param name="rootPath">Корневой путь хранилища (по умолчанию — временный каталог теста).</param>
    /// <returns>Экземпляр <see cref="DigestService"/>.</returns>
    private DigestService CreateService(int windowHours = 24, bool withRecipients = true, string? rootPath = null)
    {
        DigestSettings digestSettings = new() { WindowHours = windowHours };

        if (withRecipients)
            digestSettings.Recipients.Add(Recipient);

        return new DigestService(
            _dbContext,
            Options.Create(new ReportingSettings
            {
                RootPath = rootPath ?? _storageDirectory.Path,
                Digest = digestSettings
            }),
            _publishEndpointMock.Object,
            _timeProvider,
            NullLogger<DigestService>.Instance);
    }

    /// <summary>
    /// Создаёт закупку с заданным состоянием, типом и временем последнего обновления.
    /// </summary>
    /// <param name="number">Номер закупки.</param>
    /// <param name="state">Состояние закупки.</param>
    /// <param name="type">Тип закупки.</param>
    /// <param name="updatedAt">Время последнего обновления (UTC); по умолчанию — час назад.</param>
    /// <returns>Сущность закупки.</returns>
    private ProcurementEntity CreateProcurement(
        string number,
        string state = "Reported",
        string type = "Primary",
        DateTime? updatedAt = null) => new()
        {
            Number = number,
            Type = type,
            Responsible = "Иванов И.И.",
            Deadline = DateOnly.FromDateTime(UtcNow.AddDays(-1)),
            State = state,
            CreatedAt = UtcNow.AddDays(-5),
            UpdatedAt = updatedAt ?? UtcNow.AddHours(-1)
        };

    /// <summary>
    /// Создаёт вложение закупки (для вложения объявления контрагент не задаётся).
    /// </summary>
    /// <param name="procurementId">Идентификатор закупки.</param>
    /// <param name="contractor">Имя контрагента.</param>
    /// <param name="fileName">Имя файла.</param>
    /// <returns>Сущность вложения.</returns>
    private AttachmentEntity CreateAttachment(Guid procurementId, string? contractor, string fileName) => new()
    {
        MessageId = Guid.NewGuid(),
        ProcurementId = procurementId,
        Contractor = contractor,
        FileName = fileName,
        StoragePath = $"2024/{procurementId}/{fileName}",
        SavedAt = UtcNow.AddDays(-1)
    };

    /// <summary>
    /// Сохраняет закупки и накопленные вложения в тестовую БД.
    /// </summary>
    /// <param name="procurements">Закупки.</param>
    /// <returns>Задача сохранения.</returns>
    private async Task SeedAsync(params ProcurementEntity[] procurements)
    {
        _dbContext.Procurements.AddRange(procurements);

        await _dbContext.SaveChangesAsync();
    }

    /// <summary>
    /// Добавляет вложения к ранее сохранённым закупкам.
    /// </summary>
    /// <param name="attachments">Вложения.</param>
    /// <returns>Задача сохранения.</returns>
    private async Task SeedAttachmentsAsync(params AttachmentEntity[] attachments)
    {
        _dbContext.Attachments.AddRange(attachments);

        await _dbContext.SaveChangesAsync();
    }

    /// <summary>
    /// Завершённые в окне закупки попадают в дайджест: PDF сохраняется по пути
    /// <c>{RootPath}/digests/{yyyy-MM-dd}.pdf</c>, а событие <see cref="DigestReady"/> публикуется
    /// с темой, текстом, получателями и корреляцией (ТЗ §3.3.2, §3.3.3).
    /// </summary>
    [Fact]
    public async Task RunAsync_ReportedProcurementsInWindow_GeneratesPdfAndPublishesDigestReady()
    {
        // Arrange
        ProcurementEntity primary = CreateProcurement(PrimaryNumber);
        ProcurementEntity rebooking = CreateProcurement(
            RebookingNumber,
            type: "Rebooking",
            updatedAt: UtcNow.AddHours(-2));

        await SeedAsync(primary, rebooking);
        await SeedAttachmentsAsync(
            CreateAttachment(primary.Id, null, "documentation.pdf"),
            CreateAttachment(primary.Id, "ООО Ромашка", "proposal-1.pdf"),
            CreateAttachment(rebooking.Id, "Альфа", "offer.pdf"));

        DigestService service = CreateService();

        // Act
        string? digestPath = await service.RunAsync();

        // Assert: PDF создан по ожидаемому пути и содержит оба блока.
        Assert.Equal(GetExpectedDigestPath(), digestPath);
        Assert.True(File.Exists(digestPath), $"Дайджест не найден: {digestPath}");

        string pdfText = PdfTestHelper.ReadText(digestPath!);

        Assert.Contains("Информация о дне", pdfText);
        Assert.Contains("Количество завершённых торгов: 2", pdfText);
        Assert.Contains(PrimaryNumber, pdfText);
        Assert.Contains(RebookingNumber, pdfText);
        Assert.Contains("Переторжка", pdfText);

        // Assert: событие рассылки опубликовано с корректными полями.
        Assert.NotNull(_publishedMessage);
        Assert.Equal(digestPath, _publishedMessage!.DigestPath);
        Assert.Equal(DateOnly.FromDateTime(UtcNow), _publishedMessage.DigestDate);
        Assert.Equal([Recipient], _publishedMessage.Recipients);
        Assert.Equal(
            $"Дайджест закупок за {DateOnly.FromDateTime(UtcNow):dd.MM.yyyy}",
            _publishedMessage.Subject);
        Assert.Contains("были завершены 2 торгов", _publishedMessage.Body);
        Assert.Equal($"digest-{DateOnly.FromDateTime(UtcNow):yyyy-MM-dd}", _publishedMessage.CorrelationId);

        _publishEndpointMock.Verify(
            endpoint => endpoint.Publish(It.IsAny<DigestReady>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    /// <summary>
    /// Количество предложений считается по уникальным контрагентам: несколько файлов одного
    /// контрагента (в том числе с пробелом по краям) дают одну строку в счётчике (ТЗ §3.3.2).
    /// </summary>
    [Fact]
    public async Task RunAsync_MultipleFilesPerContractor_CountsUniqueContractors()
    {
        // Arrange
        ProcurementEntity procurement = CreateProcurement(PrimaryNumber);
        await SeedAsync(procurement);

        await SeedAttachmentsAsync(
            CreateAttachment(procurement.Id, "ООО Ромашка", "proposal-1.pdf"),
            CreateAttachment(procurement.Id, "ООО Ромашка ", "proposal-2.pdf"),
            CreateAttachment(procurement.Id, "Альфа", "offer.pdf"));

        DigestService service = CreateService();

        // Act
        string? digestPath = await service.RunAsync();

        // Assert: в строке закупки указано 2 предложения, а не 3 файла
        // (PdfPig склеивает текст ячеек таблицы без разделителей — «…Закупка2»).
        string pdfText = PdfTestHelper.ReadText(digestPath!);

        Assert.Contains("ЗК-2024-00123Закупка2", pdfText);
        Assert.DoesNotContain("ЗК-2024-00123Закупка3", pdfText);
    }

    /// <summary>
    /// Закупка, завершённая раньше окна <c>WindowHours</c>, в дайджест не попадает:
    /// PDF не создаётся, событие не публикуется.
    /// </summary>
    [Fact]
    public async Task RunAsync_ProcurementOutsideWindow_ReturnsNullWithoutPublishing()
    {
        // Arrange
        ProcurementEntity procurement = CreateProcurement(
            PrimaryNumber,
            updatedAt: UtcNow.AddHours(-30));

        await SeedAsync(procurement);

        DigestService service = CreateService(windowHours: 24);

        // Act
        string? digestPath = await service.RunAsync();

        // Assert
        Assert.Null(digestPath);
        Assert.False(File.Exists(GetExpectedDigestPath()), "Дайджест не должен создаваться вне окна");
        Assert.Null(_publishedMessage);

        _publishEndpointMock.Verify(
            endpoint => endpoint.Publish(It.IsAny<DigestReady>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Если завершённых закупок нет (в выборке только <c>Open</c>), дайджест не формируется
    /// и событие не публикуется (ТЗ §3.3.2).
    /// </summary>
    [Fact]
    public async Task RunAsync_NoCompletedProcurements_ReturnsNullWithoutPublishing()
    {
        // Arrange
        await SeedAsync(CreateProcurement(PrimaryNumber, state: "Open"));

        DigestService service = CreateService();

        // Act
        string? digestPath = await service.RunAsync();

        // Assert
        Assert.Null(digestPath);
        Assert.Null(_publishedMessage);
    }

    /// <summary>
    /// Симуляция нескольких дней через <see cref="FakeTimeProvider"/>: в первый день закупка
    /// попадает в окно дайджеста, а после сдвига времени вперёд за пределы <c>WindowHours</c>
    /// окно становится пустым — новый дайджест не формируется.
    /// </summary>
    [Fact]
    public async Task RunAsync_FakeTimeProviderAdvancedBeyondWindow_ReturnsNull()
    {
        // Arrange: закупка завершена час назад по «виртуальным» часам.
        await SeedAsync(CreateProcurement(PrimaryNumber));

        DigestService service = CreateService(windowHours: 24);

        // Act 1: первый запуск — закупка ещё в окне.
        string? firstDigestPath = await service.RunAsync();

        // Assert 1: дайджест сформирован.
        Assert.Equal(GetExpectedDigestPath(), firstDigestPath);
        Assert.NotNull(_publishedMessage);

        // Act 2: прошло двое суток — закупка вышла из 24-часового окна.
        _timeProvider.Advance(TimeSpan.FromDays(2));

        // Assert 2: дайджест не формируется и событие не публикуется повторно.
        _publishedMessage = null;

        string? secondDigestPath = await service.RunAsync();

        Assert.Null(secondDigestPath);
        Assert.Null(_publishedMessage);
    }

    /// <summary>
    /// Пустой список получателей не блокирует формирование дайджеста: PDF создаётся,
    /// событие публикуется с пустым списком адресатов (рассылка — ответственность подписчика).
    /// </summary>
    [Fact]
    public async Task RunAsync_EmptyRecipients_StillPublishesDigestReady()
    {
        // Arrange
        await SeedAsync(CreateProcurement(PrimaryNumber));

        DigestService service = CreateService(withRecipients: false);

        // Act
        string? digestPath = await service.RunAsync();

        // Assert
        Assert.NotNull(digestPath);
        Assert.NotNull(_publishedMessage);
        Assert.Empty(_publishedMessage!.Recipients);

        _publishEndpointMock.Verify(
            endpoint => endpoint.Publish(It.IsAny<DigestReady>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    /// <summary>
    /// Незаданный корневой путь хранилища — ошибка конфигурации: сервис не должен молча
    /// «терять» дайджест, поэтому выбрасывается <see cref="InvalidOperationException"/>.
    /// </summary>
    [Fact]
    public async Task RunAsync_MissingRootPath_ThrowsInvalidOperationException()
    {
        // Arrange
        DigestService service = CreateService(rootPath: string.Empty);

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RunAsync());
    }
}
