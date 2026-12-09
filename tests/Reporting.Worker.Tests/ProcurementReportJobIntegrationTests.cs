using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Procurement.Data;
using Procurement.Data.Entities;
using Procurement.Testing;

using Reporting.Worker.Jobs;

namespace Reporting.Worker.Tests;

/// <summary>
/// Интеграционные тесты <see cref="ProcurementReportJob"/> на реальном PostgreSQL (Testcontainers):
/// проверяют то, что не может проверить InMemory-провайдер — смену состояния закупки
/// <c>Open → Reported</c> одним <c>ExecuteUpdateAsync</c> и повторный запуск без перегенерации отчёта (ТЗ §3.3.1, §8).
/// </summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Integration")]
public sealed class ProcurementReportJobIntegrationTests : IAsyncLifetime
{   
    /// <summary>
    /// Настраивает QuestPDF до генерации PDF внутри задачи.
    /// </summary>
    static ProcurementReportJobIntegrationTests() => PdfTestHelper.EnsureConfigured();

    /// <summary>
    /// Фикстура с запущенным контейнером PostgreSQL.
    /// </summary>
    private readonly PostgreSqlContainerFixture _fixture;

    /// <summary>
    /// Временный каталог файлового хранилища отчётов.
    /// </summary>
    private readonly TemporaryDirectory _storageDirectory = new("ReportingJobIntegrationTests");

    /// <summary>
    /// Инициализирует тестовый класс фикстурой контейнера PostgreSQL.
    /// </summary>
    /// <param name="fixture">Фикстура контейнера (создаётся xUnit).</param>
    public ProcurementReportJobIntegrationTests(PostgreSqlContainerFixture fixture) => _fixture = fixture;

    /// <summary>
    /// Очищает таблицы перед каждым тестом.
    /// </summary>
    /// <returns>Задача, завершающаяся после очистки.</returns>
    public Task InitializeAsync() => _fixture.ResetDatabaseAsync();

    /// <summary>
    /// Удаляет временный каталог отчётов после теста.
    /// </summary>
    /// <returns>Завершённая задача.</returns>
    public Task DisposeAsync()
    {
        _storageDirectory.Dispose();
        return Task.CompletedTask;
    }

    /// <summary>
    /// Создаёт провайдер DI с контекстом БД, подключённым к тестовому контейнеру PostgreSQL.
    /// </summary>
    /// <returns>Провайдер DI теста.</returns>
    private ServiceProvider CreateServiceProvider()
    {
        ServiceCollection services = new();
        services.AddDbContext<ProcurementDbContext>(options => options.UseNpgsql(_fixture.ConnectionString));

        return services.BuildServiceProvider();
    }

    /// <summary>
    /// Создаёт задачу формирования отчётов, работающую с тестовой БД.
    /// </summary>
    /// <param name="serviceProvider">Провайдер DI теста.</param>
    /// <returns>Экземпляр <see cref="ProcurementReportJob"/>.</returns>
    private ProcurementReportJob CreateJob(IServiceProvider serviceProvider) =>
        ReportJobTestHarness.CreateJob(
            serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            _storageDirectory.Path);

    /// <summary>
    /// Возвращает путь к отчёту закупки: <c>{RootPath}/2024/{Номер}/report.pdf</c>.
    /// </summary>
    /// <param name="number">Номер закупки.</param>
    /// <returns>Полный путь к PDF-отчёту.</returns>
    private string GetExpectedReportPath(string number) =>
        Path.Combine(_storageDirectory.Path, "2024", number, "report.pdf");

    /// <summary>
    /// Описание вложения, сохраняемого в тестовую БД.
    /// </summary>
    /// <param name="Contractor">Имя контрагента (для вложения объявления — <c>null</c>).</param>
    /// <param name="FileName">Имя файла (уникально в рамках письма).</param>
    /// <param name="SavedAt">Дата сохранения файла.</param>
    private sealed record SeedAttachment(string? Contractor, string FileName, DateTime SavedAt);

    /// <summary>
    /// Создаёт закупку с истёкшим сроком подачи заявок.
    /// </summary>
    /// <param name="number">Номер закупки.</param>
    /// <param name="state">Состояние закупки.</param>
    /// <returns>Сущность закупки.</returns>
    private static ProcurementEntity CreateProcurement(string number, string state = "Open") => new()
    {
        Number = number,
        Type = "Primary",
        Responsible = "Иванов И.И.",
        Deadline = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-2)),
        State = state,
        CreatedAt = DateTime.UtcNow.AddDays(-10),
        UpdatedAt = DateTime.UtcNow.AddDays(-10)
    };

    /// <summary>
    /// Сохраняет закупку с письмом и вложениями в тестовый PostgreSQL.
    /// </summary>
    /// <param name="procurement">Закупка.</param>
    /// <param name="attachments">Вложения (контрагент, имя файла, дата сохранения).</param>
    /// <returns>Задача сохранения.</returns>
    private async Task SeedAsync(ProcurementEntity procurement, params SeedAttachment[] attachments)
    {
        await using ProcurementDbContext dbContext = _fixture.CreateDbContext();

        EmailEntity email = new()
        {
            MessageId = Guid.NewGuid(),
            FromAddress = "ivanov@home-domain.local",
            Subject = $"Объявление закупки {procurement.Number}",
            Status = EmailStatus.Processed,
            Classification = EmailClassification.Announcement,
            ReceivedAt = DateTime.UtcNow.AddDays(-10),
            ProcessedAt = DateTime.UtcNow.AddDays(-10)
        };

        dbContext.Emails.Add(email);
        dbContext.Procurements.Add(procurement);

        foreach (SeedAttachment attachment in attachments)
        {
            dbContext.Attachments.Add(new AttachmentEntity
            {
                MessageId = email.MessageId,
                ProcurementId = procurement.Id,
                Contractor = attachment.Contractor,
                FileName = attachment.FileName,
                StoragePath = $"2024/{procurement.Number}/{attachment.FileName}",
                SavedAt = attachment.SavedAt
            });
        }

        await dbContext.SaveChangesAsync();
    }

    /// <summary>
    /// Загружает закупку из тестовой БД без отслеживания изменений.
    /// </summary>
    /// <param name="procurementId">Идентификатор закупки.</param>
    /// <returns>Актуальное состояние закупки.</returns>
    private async Task<ProcurementEntity> LoadProcurementAsync(Guid procurementId)
    {
        await using ProcurementDbContext dbContext = _fixture.CreateDbContext();

        return await dbContext.Procurements
            .AsNoTracking()
            .SingleAsync(procurement => procurement.Id == procurementId);
    }

    /// <summary>
    /// Загружает все записи об отчётах из тестовой БД.
    /// </summary>
    /// <returns>Список записей об отчётах.</returns>
    private async Task<List<ReportEntity>> LoadReportsAsync()
    {
        await using ProcurementDbContext dbContext = _fixture.CreateDbContext();

        return await dbContext.Reports.AsNoTracking().ToListAsync();
    }

    /// <summary>
    /// Закупка с истёкшим сроком подачи заявок на реальном PostgreSQL: формируется PDF-отчёт,
    /// создаётся запись в <c>reports</c>, а состояние закупки меняется <c>Open → Reported</c>
    /// с обновлением <c>UpdatedAt</c> (ТЗ §3.3.1, §8).
    /// </summary>
    [Fact]
    public async Task Execute_ExpiredProcurement_TransitionsStateToReportedAndWritesReport()
    {
        // Arrange
        string number = PostgreSqlContainerFixture.CreateUniqueProcurementNumber();
        ProcurementEntity procurement = CreateProcurement(number);
        DateTime seededUpdatedAt = procurement.UpdatedAt;

        await SeedAsync(
            procurement,
            new SeedAttachment(null, "documentation.pdf", DateTime.UtcNow.AddDays(-9)),
            new SeedAttachment("ООО Ромашка", "proposal.pdf", DateTime.UtcNow.AddDays(-5)));

        using ServiceProvider serviceProvider = CreateServiceProvider();
        ProcurementReportJob job = CreateJob(serviceProvider);

        // Act
        await job.Execute(ReportJobTestHarness.CreateJobContext());

        // Assert: состояние закупки изменено одним UPDATE (ExecuteUpdateAsync).
        ProcurementEntity savedProcurement = await LoadProcurementAsync(procurement.Id);
        Assert.Equal("Reported", savedProcurement.State);
        Assert.True(savedProcurement.UpdatedAt > seededUpdatedAt);

        // Assert: отчёт сформирован, записан в БД и содержит контрагента.
        ReportEntity report = Assert.Single(await LoadReportsAsync());
        Assert.Equal(number, report.ProcurementNumber);

        string reportPath = GetExpectedReportPath(number);
        Assert.Equal(reportPath, report.ReportPath);
        Assert.True(File.Exists(reportPath), $"Отчёт не найден: {reportPath}");

        string pdfText = PdfTestHelper.ReadText(reportPath);
        Assert.Contains(number, pdfText);
        Assert.Contains("ООО Ромашка", pdfText);
    }

    /// <summary>
    /// Повторный запуск задачи не перегенерирует отчёт: закупка уже в состоянии <c>Reported</c>
    /// и не попадает в выборку, поэтому запись в <c>reports</c> не меняется (ТЗ §3.3.1, §8).
    /// </summary>
    [Fact]
    public async Task Execute_SecondRun_DoesNotRegenerateReport()
    {
        // Arrange
        string number = PostgreSqlContainerFixture.CreateUniqueProcurementNumber();
        ProcurementEntity procurement = CreateProcurement(number);

        await SeedAsync(
            procurement,
            new SeedAttachment("ООО Ромашка", "proposal.pdf", DateTime.UtcNow.AddDays(-5)));

        using ServiceProvider serviceProvider = CreateServiceProvider();
        ProcurementReportJob job = CreateJob(serviceProvider);

        // Act: первый запуск формирует отчёт и переводит закупку в Reported.
        await job.Execute(ReportJobTestHarness.CreateJobContext());

        ReportEntity firstReport = Assert.Single(await LoadReportsAsync());

        // Act: второй запуск не должен ничего перегенерировать.
        await job.Execute(ReportJobTestHarness.CreateJobContext());

        // Assert
        ProcurementEntity savedProcurement = await LoadProcurementAsync(procurement.Id);
        Assert.Equal("Reported", savedProcurement.State);

        ReportEntity secondReport = Assert.Single(await LoadReportsAsync());
        Assert.Equal(firstReport.ProcurementNumber, secondReport.ProcurementNumber);
        Assert.Equal(firstReport.ReportPath, secondReport.ReportPath);
        Assert.Equal(firstReport.GeneratedAt, secondReport.GeneratedAt);
    }
}
