using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Procurement.Data;
using Procurement.Data.Entities;
using Procurement.Testing;
using Reporting.Worker.Jobs;

namespace Reporting.Worker.Tests;

/// <summary>
/// Юнит-тесты <see cref="ProcurementReportJob"/> на InMemory-провайдере:
/// выборка закупок с истёкшим сроком подачи заявок и граница «сегодня»,
/// агрегация контрагентов и генерация PDF-отчёта (проверяется через PdfPig).
/// <para>
/// Особенность провайдера: InMemory не поддерживает <c>ExecuteUpdateAsync</c>, поэтому смена
/// состояния <c>Open → Reported</c> проверяется в интеграционных тестах на PostgreSQL.
/// Артефакты отчёта (PDF в хранилище и запись в таблице <c>reports</c>) создаются до смены состояния,
/// поэтому юнит-тесты проверяют именно их.
/// </para>
/// </summary>
public sealed class ProcurementReportJobTests : IDisposable
{
    /// <summary>
    /// Номер закупки, из которого извлекается год для папки отчёта.
    /// </summary>
    private const string ProcurementNumber = "ЗК-2024-00123";

    /// <summary>
    /// ФИО ответственного, выводимое в отчёт.
    /// </summary>
    private const string Responsible = "Иванов И.И.";

    /// <summary>
    /// Настраивает QuestPDF до генерации PDF внутри тестируемого кода.
    /// </summary>
    static ProcurementReportJobTests() => PdfTestHelper.EnsureConfigured();

    /// <summary>
    /// Временный каталог файлового хранилища, удаляемый после теста.
    /// </summary>
    private readonly TemporaryDirectory _storageDirectory = new("ReportingJobTests");

    /// <summary>
    /// Провайдер DI с контекстом БД (InMemory), созданный в текущем тесте.
    /// </summary>
    private ServiceProvider? _serviceProvider;

    /// <summary>
    /// Освобождает провайдер DI и временный каталог.
    /// </summary>
    public void Dispose()
    {
        _serviceProvider?.Dispose();
        _storageDirectory.Dispose();
    }

    /// <summary>
    /// Создаёт провайдер DI с изолированной InMemory-базой.
    /// </summary>
    /// <returns>Провайдер DI теста.</returns>
    private ServiceProvider CreateServiceProvider()
    {
        // Имя базы вычисляется один раз: InMemory-хранилище общее для всех областей видимости
        // только при одинаковом имени базы данных.
        string databaseName = $"ProcurementReportJobTests_{Guid.NewGuid():N}";

        ServiceCollection services = new();
        services.AddDbContext<ProcurementDbContext>(options =>
            options.UseInMemoryDatabase(databaseName));

        _serviceProvider = services.BuildServiceProvider();

        return _serviceProvider;
    }

    /// <summary>
    /// Создаёт закупку с заданным состоянием и сроком подачи заявок.
    /// </summary>
    /// <param name="number">Номер закупки.</param>
    /// <param name="deadline">Срок подачи заявок.</param>
    /// <param name="state">Состояние закупки.</param>
    /// <param name="type">Тип закупки.</param>
    /// <returns>Сущность закупки.</returns>
    private static ProcurementEntity CreateProcurement(
        string number,
        DateOnly? deadline,
        string state = "Open",
        string type = "Primary") => new()
        {
            Number = number,
            Type = type,
            Responsible = Responsible,
            Deadline = deadline,
            State = state,
            CreatedAt = DateTime.UtcNow.AddDays(-10),
            UpdatedAt = DateTime.UtcNow.AddDays(-10)
        };

    /// <summary>
    /// Создаёт вложение-предложение контрагента (или вложение объявления, если контрагент не задан).
    /// </summary>
    /// <param name="procurementId">Идентификатор закупки.</param>
    /// <param name="contractor">Имя контрагента.</param>
    /// <param name="fileName">Имя файла.</param>
    /// <param name="savedAt">Дата сохранения файла (дата подачи предложения).</param>
    /// <returns>Сущность вложения.</returns>
    private static AttachmentEntity CreateAttachment(
        Guid procurementId,
        string? contractor,
        string fileName,
        DateTime savedAt) => new()
        {
            MessageId = Guid.NewGuid(),
            ProcurementId = procurementId,
            Contractor = contractor,
            FileName = fileName,
            StoragePath = $"2024/{ProcurementNumber}/{fileName}",
            SavedAt = savedAt
        };

    /// <summary>
    /// Сохраняет закупку и её вложения в тестовую БД.
    /// </summary>
    /// <param name="serviceProvider">Провайдер DI теста.</param>
    /// <param name="procurement">Закупка.</param>
    /// <param name="attachments">Вложения закупки.</param>
    /// <returns>Задача сохранения.</returns>
    private static async Task SeedAsync(
        IServiceProvider serviceProvider,
        ProcurementEntity procurement,
        params AttachmentEntity[] attachments)
    {
        using IServiceScope scope = serviceProvider.CreateScope();
        ProcurementDbContext dbContext = scope.ServiceProvider.GetRequiredService<ProcurementDbContext>();

        dbContext.Procurements.Add(procurement);
        dbContext.Attachments.AddRange(attachments);

        await dbContext.SaveChangesAsync();
    }

    /// <summary>
    /// Возвращает ожидаемый путь к отчёту: <c>{RootPath}/{Год}/{Номер}/report.pdf</c> (ТЗ §3.3.1).
    /// </summary>
    /// <param name="number">Номер закупки.</param>
    /// <returns>Полный путь к PDF-отчёту.</returns>
    private string GetExpectedReportPath(string number) =>
        Path.Combine(_storageDirectory.Path, "2024", number, "report.pdf");

    /// <summary>
    /// Возвращает все записи об отчётах из тестовой БД.
    /// </summary>
    /// <param name="serviceProvider">Провайдер DI теста.</param>
    /// <returns>Список записей об отчётах.</returns>
    private static async Task<List<ReportEntity>> LoadReportsAsync(IServiceProvider serviceProvider)
    {
        using IServiceScope scope = serviceProvider.CreateScope();
        ProcurementDbContext dbContext = scope.ServiceProvider.GetRequiredService<ProcurementDbContext>();

        return await dbContext.Reports.AsNoTracking().ToListAsync();
    }

    /// <summary>
    /// Закупка в состоянии <c>Open</c> с истёкшим сроком подачи заявок: формируется PDF-отчёт
    /// в папке <c>{Год}/{Номер}/report.pdf</c> с данными закупки и контрагентами,
    /// а в таблицу <c>reports</c> записывается путь к отчёту (ТЗ §3.3.1, §8).
    /// </summary>
    [Fact]
    public async Task Execute_ExpiredProcurement_GeneratesPdfReportAndReportRecord()
    {
        // Arrange
        ServiceProvider serviceProvider = CreateServiceProvider();

        ProcurementEntity procurement = CreateProcurement(
            ProcurementNumber,
            DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-2)));

        await SeedAsync(
            serviceProvider,
            procurement,
            CreateAttachment(procurement.Id, null, "documentation.pdf", DateTime.UtcNow.AddDays(-9)),
            CreateAttachment(procurement.Id, "ООО Ромашка", "proposal.pdf", DateTime.UtcNow.AddDays(-5)));

        ProcurementReportJob job = ReportJobTestHarness.CreateJob(
            serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            _storageDirectory.Path);

        // Act
        await job.Execute(ReportJobTestHarness.CreateJobContext());

        // Assert: отчёт сохранён в корень папки закупки и читается как PDF.
        string reportPath = GetExpectedReportPath(ProcurementNumber);
        Assert.True(File.Exists(reportPath), $"Отчёт не найден: {reportPath}");

        string pdfText = PdfTestHelper.ReadText(reportPath);
        Assert.Contains(ProcurementNumber, pdfText);
        Assert.Contains(Responsible, pdfText);
        Assert.Contains("Тип торгов: Закупка", pdfText);

        // В отчёт попадают только контрагенты (вложения объявления без Contractor не учитываются).
        Assert.Contains("ООО Ромашка", pdfText);

        // Assert: в таблице reports ровно одна запись с путём к сформированному отчёту.
        ReportEntity report = Assert.Single(await LoadReportsAsync(serviceProvider));
        Assert.Equal(ProcurementNumber, report.ProcurementNumber);
        Assert.Equal(reportPath, report.ReportPath);
        Assert.True(report.GeneratedAt > DateTime.UtcNow.AddMinutes(-5));
    }

    /// <summary>
    /// Выборка закупок: отчёт формируется только для закупок в состоянии <c>Open</c> с непустым
    /// сроком подачи заявок строго меньше сегодняшней даты. Закупка со сроком «сегодня» ещё активна
    /// (граница «сегодня»), а закупки с будущим/пустым сроком и в состоянии <c>Reported</c> пропускаются (ТЗ §3.3.1).
    /// </summary>
    [Fact]
    public async Task Execute_ProcurementsNotOverdueToday_AreSkipped()
    {
        // Arrange
        ServiceProvider serviceProvider = CreateServiceProvider();

        DateOnly today = DateOnly.FromDateTime(DateTime.UtcNow);

        string expiredNumber = "ЗК-2024-00101";
        ProcurementEntity expired = CreateProcurement(expiredNumber, today.AddDays(-2));

        await SeedAsync(
            serviceProvider,
            expired,
            CreateAttachment(expired.Id, "ООО Ромашка", "proposal.pdf", DateTime.UtcNow.AddDays(-2)));

        await SeedAsync(serviceProvider, CreateProcurement("ЗК-2024-00102", today));
        await SeedAsync(serviceProvider, CreateProcurement("ЗК-2024-00103", today.AddDays(1)));
        await SeedAsync(serviceProvider, CreateProcurement("ЗК-2024-00104", today.AddDays(-1), state: "Reported"));
        await SeedAsync(serviceProvider, CreateProcurement("ЗК-2024-00105", deadline: null));

        ProcurementReportJob job = ReportJobTestHarness.CreateJob(
            serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            _storageDirectory.Path);

        // Act
        await job.Execute(ReportJobTestHarness.CreateJobContext());

        // Assert: отчёт сформирован только по просроченной закупке в состоянии Open.
        ReportEntity report = Assert.Single(await LoadReportsAsync(serviceProvider));
        Assert.Equal(expiredNumber, report.ProcurementNumber);

        string[] generatedReports = Directory.GetFiles(
            _storageDirectory.Path,
            "report.pdf",
            SearchOption.AllDirectories);

        Assert.Equal(GetExpectedReportPath(expiredNumber), Assert.Single(generatedReports));
    }

    /// <summary>
    /// Агрегация контрагентов: одинаковые контрагенты (с точки зрения сравнения без учёта регистра
    /// и пробелов по краям) учитываются один раз, датой подачи считается самое раннее сохранение файла,
    /// строки сортируются по дате подачи (ТЗ §3.3.1).
    /// </summary>
    [Fact]
    public async Task Execute_SeveralFilesPerContractor_AggregatesUniqueContractorsSortedBySubmissionDate()
    {
        // Arrange
        ServiceProvider serviceProvider = CreateServiceProvider();

        ProcurementEntity procurement = CreateProcurement(
            ProcurementNumber,
            DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-2)));

        await SeedAsync(
            serviceProvider,
            procurement,
            CreateAttachment(procurement.Id, "ООО Ромашка", "proposal-1.pdf", DateTime.UtcNow.AddDays(-5)),
            CreateAttachment(procurement.Id, "ООО Ромашка ", "proposal-2.pdf", DateTime.UtcNow.AddDays(-1)),
            CreateAttachment(procurement.Id, "Альфа", "offer.pdf", DateTime.UtcNow.AddDays(-3)),
            CreateAttachment(procurement.Id, null, "documentation.pdf", DateTime.UtcNow.AddDays(-9)));

        ProcurementReportJob job = ReportJobTestHarness.CreateJob(
            serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            _storageDirectory.Path);

        // Act
        await job.Execute(ReportJobTestHarness.CreateJobContext());

        // Assert: контрагент выведен один раз — все его вложения агрегированы.
        string pdfText = PdfTestHelper.ReadText(GetExpectedReportPath(ProcurementNumber));

        Assert.Single(Regex.Matches(pdfText, "ООО Ромашка"));
        Assert.Single(Regex.Matches(pdfText, "Альфа"));

        // Assert: строка «Ромашка» стоит раньше «Альфа» — сортировка по дате первого предложения.
        int romashkaPosition = pdfText.IndexOf("ООО Ромашка", StringComparison.Ordinal);
        int alfaPosition = pdfText.IndexOf("Альфа", StringComparison.Ordinal);

        Assert.True(romashkaPosition >= 0);
        Assert.True(romashkaPosition < alfaPosition, "Контрагенты должны быть отсортированы по дате подачи");
    }

    /// <summary>
    /// Если у закупки нет предложений контрагентов (только вложения объявления без контрагента),
    /// в отчёт выводится сообщение «Предложения отсутствуют», а генерация завершается успешно (ТЗ §3.3.1).
    /// </summary>
    [Fact]
    public async Task Execute_NoContractorAttachments_WritesEmptyProposalsMessage()
    {
        // Arrange
        ServiceProvider serviceProvider = CreateServiceProvider();

        ProcurementEntity procurement = CreateProcurement(
            ProcurementNumber,
            DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-2)));

        await SeedAsync(
            serviceProvider,
            procurement,
            CreateAttachment(procurement.Id, null, "documentation.pdf", DateTime.UtcNow.AddDays(-9)));

        ProcurementReportJob job = ReportJobTestHarness.CreateJob(
            serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            _storageDirectory.Path);

        // Act
        await job.Execute(ReportJobTestHarness.CreateJobContext());

        // Assert
        string pdfText = PdfTestHelper.ReadText(GetExpectedReportPath(ProcurementNumber));

        Assert.Contains("Предложения отсутствуют", pdfText);
        Assert.Single(await LoadReportsAsync(serviceProvider));
    }

    /// <summary>
    /// Переторжка отображается в отчёте как «Переторжка», а не как первичная закупка (ТЗ §3.2.3).
    /// </summary>
    [Fact]
    public async Task Execute_RebookingProcurement_WritesRebookingTypeToPdf()
    {
        // Arrange
        ServiceProvider serviceProvider = CreateServiceProvider();

        ProcurementEntity procurement = CreateProcurement(
            ProcurementNumber,
            DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1)),
            type: "Rebooking");

        await SeedAsync(serviceProvider, procurement);

        ProcurementReportJob job = ReportJobTestHarness.CreateJob(
            serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            _storageDirectory.Path);

        // Act
        await job.Execute(ReportJobTestHarness.CreateJobContext());

        // Assert
        string pdfText = PdfTestHelper.ReadText(GetExpectedReportPath(ProcurementNumber));

        Assert.Contains("Тип торгов: Переторжка", pdfText);
    }

    /// <summary>
    /// Симуляция работы в течение нескольких дней через <see cref="FakeTimeProvider"/>:
    /// пока срок подачи заявок не наступил, отчёт не формируется; после сдвига времени вперёд
    /// закупка попадает в выборку, а <c>GeneratedAt</c> пишется по «виртуальному» времени.
    /// </summary>
    [Fact]
    public async Task Execute_FakeTimeProviderAdvancedForward_GeneratesReportOnlyAfterDeadline()
    {
        // Arrange: «сегодня» — 10.01.2026, срок подачи заявок — 11.01.2026.
        FakeTimeProvider timeProvider = new(new DateTimeOffset(2026, 1, 10, 12, 0, 0, TimeSpan.Zero));
        ServiceProvider serviceProvider = CreateServiceProvider();

        ProcurementEntity procurement = CreateProcurement(ProcurementNumber, new DateOnly(2026, 1, 11));

        await SeedAsync(
            serviceProvider,
            procurement,
            CreateAttachment(
                procurement.Id,
                "ООО Ромашка",
                "proposal.pdf",
                timeProvider.GetUtcNow().UtcDateTime.AddDays(-1)));

        ProcurementReportJob job = ReportJobTestHarness.CreateJob(
            serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            _storageDirectory.Path,
            timeProvider);

        // Act 1: дедлайн ещё не наступил — закупка не должна попасть в выборку.
        await job.Execute(ReportJobTestHarness.CreateJobContext());

        // Assert 1: отчёт и запись в таблице reports отсутствуют.
        Assert.Empty(await LoadReportsAsync(serviceProvider));
        Assert.False(File.Exists(GetExpectedReportPath(ProcurementNumber)));

        // Act 2: сдвигаем время на два дня вперёд — дедлайн становится просроченным.
        timeProvider.Advance(TimeSpan.FromDays(2));

        await job.Execute(ReportJobTestHarness.CreateJobContext());

        // Assert 2: отчёт сформирован, GeneratedAt равен «виртуальному» текущему времени.
        string reportPath = GetExpectedReportPath(ProcurementNumber);
        Assert.True(File.Exists(reportPath), $"Отчёт не найден: {reportPath}");

        ReportEntity report = Assert.Single(await LoadReportsAsync(serviceProvider));
        Assert.Equal(timeProvider.GetUtcNow().UtcDateTime, report.GeneratedAt);
    }

    /// <summary>
    /// Незаданный корневой путь хранилища — ошибка конфигурации: задача не должна молча
    /// «терять» отчёты, поэтому выбрасывается <see cref="InvalidOperationException"/>.
    /// </summary>
    [Fact]
    public async Task Execute_MissingRootPath_ThrowsInvalidOperationException()
    {
        // Arrange
        ServiceProvider serviceProvider = CreateServiceProvider();

        ProcurementReportJob job = ReportJobTestHarness.CreateJob(
            serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            rootPath: string.Empty);

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => job.Execute(ReportJobTestHarness.CreateJobContext()));
    }
}
