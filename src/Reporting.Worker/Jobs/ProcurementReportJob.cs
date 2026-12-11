using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Procurement.Data;
using Procurement.Data.Entities;
using Quartz;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using Reporting.Worker.Configuration;

namespace Reporting.Worker.Jobs;

/// <summary>
/// Задача Quartz.NET, формирующая итоговый PDF-отчёт по закупкам, у которых истёк срок подачи заявок
/// (ТЗ §3.3.1). Отчёт формируется НЕ в момент объявления закупки, а после наступления дедлайна:
/// <list type="number">
/// <item>выбираются закупки в состоянии <c>Open</c> с <c>Deadline &lt; сегодня</c> (UTC);</item>
/// <item>по каждой закупке загружаются её данные и уникальный список контрагентов из таблицы <c>attachments</c>;</item>
/// <item>генерируется PDF по макету «Итоги торгов» и сохраняется в папку закупки
/// <c>{RootPath}/{Год}/{Номер}/report.pdf</c>;</item>
/// <item>закупка переводится в состояние <c>Reported</c>, чтобы повторно не попадать в выборку.</item>
/// </list>
/// </summary>
/// <param name="scopeFactory">
/// Фабрика областей видимости DI: <see cref="ProcurementDbContext"/> зарегистрирован как scoped,
/// а экземпляр Job живёт дольше одной области, поэтому контекст создаётся в отдельной области на запуск.
/// </param>
/// <param name="reportingOptions">Настройки Reporting.Worker (корневой путь хранилища, интервал опроса).</param>
/// <param name="timeProvider">
/// Поставщик текущего времени (UTC). В приложении — <see cref="TimeProvider.System"/>,
/// в тестах — <c>FakeTimeProvider</c> для симуляции работы в течение нескольких дней.
/// </param>
/// <param name="logger">Логгер.</param>
[DisallowConcurrentExecution]
public partial class ProcurementReportJob(
    IServiceScopeFactory scopeFactory,
    IOptions<ReportingSettings> reportingOptions,
    TimeProvider timeProvider,
    ILogger<ProcurementReportJob> logger) : IJob
{
    /// <summary>
    /// Состояние закупки, при котором принимаются заявки контрагентов (ТЗ §8).
    /// </summary>
    private const string OpenState = "Open";

    /// <summary>
    /// Состояние закупки после успешного формирования итогового отчёта (ТЗ §8).
    /// </summary>
    private const string ReportedState = "Reported";

    /// <summary>
    /// Тип закупки «переторжка» (ТЗ §3.2.3, §7.1).
    /// </summary>
    private const string RebookingType = "Rebooking";

    /// <summary>
    /// Имя файла итогового отчёта в корне папки закупки.
    /// </summary>
    private const string ReportFileName = "report.pdf";

    /// <inheritdoc />
    /// <remarks>
    /// Ошибка по одной закупке не прерывает обработку остальных: исключение логируется,
    /// а закупка остаётся в состоянии <c>Open</c> и будет повторно рассмотрена на следующем запуске.
    /// </remarks>
    public async Task Execute(IJobExecutionContext context)
    {
        CancellationToken cancellationToken = context.CancellationToken;

        if (string.IsNullOrWhiteSpace(reportingOptions.Value.RootPath))
        {
            throw new InvalidOperationException("Не задан корневой путь хранилища 'Reporting:RootPath'.");
        }

        DateOnly today = DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime);

        await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
        ProcurementDbContext dbContext = scope.ServiceProvider.GetRequiredService<ProcurementDbContext>();

        // Выборка закупок с истёкшим сроком подачи заявок (ТЗ §3.3.1). Берутся только закупки в состоянии Open,
        // иначе отчёт формировался бы повторно. Deadline хранится как date, поэтому сравнение идёт по дате.
        List<ProcurementEntity> dueProcurements = await dbContext.Procurements
            .AsNoTracking()
            .Where(procurement => procurement.State == OpenState
                                  && procurement.Deadline != null
                                  && procurement.Deadline < today)
            .OrderBy(procurement => procurement.Deadline)
            .ToListAsync(cancellationToken);

        if (dueProcurements.Count == 0)
        {
            logger.LogDebug(
                "Закупок с истёкшим сроком подачи заявок на {Today:dd.MM.yyyy} не найдено. Отчёты не формируются.",
                today);

            return;
        }

        logger.LogInformation(
            "Найдено закупок с истёкшим сроком подачи заявок: {ProcurementCount} (на {Today:dd.MM.yyyy}). Запуск формирования отчётов.",
            dueProcurements.Count, today);

        foreach (ProcurementEntity procurement in dueProcurements)
        {
            using (Serilog.Context.LogContext.PushProperty("CorrelationId", procurement.Number))
            {
                try
                {
                    await ProcessProcurementAsync(dbContext, procurement, cancellationToken);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    // Сбой по одной закупке не должен блокировать формирование остальных отчётов.
                    // Закупка остаётся в состоянии Open и будет обработана повторно.
                    logger.LogError(
                        exception,
                        "Не удалось сформировать итоговый отчёт по закупке {ProcurementNumber}. Закупка остаётся в состоянии {State}.",
                        procurement.Number, procurement.State);
                }
            }
        }
    }

    /// <summary>
    /// Формирует отчёт по одной закупке: собирает данные и контрагентов, генерирует PDF,
    /// сохраняет его в папку закупки и переводит закупку в состояние <c>Reported</c> (ТЗ §3.3.1).
    /// </summary>
    /// <param name="dbContext">Контекст базы данных в текущей области видимости.</param>
    /// <param name="procurement">Закупка с истёкшим сроком подачи заявок.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    private async Task ProcessProcurementAsync(
        ProcurementDbContext dbContext,
        ProcurementEntity procurement,
        CancellationToken cancellationToken)
    {
        DateTime now = timeProvider.GetUtcNow().UtcDateTime;

        logger.LogInformation(
            "Формирование итогового отчёта по закупке {ProcurementNumber} (Тип: {Type}, Срок подачи заявок: {Deadline}).",
            procurement.Number, procurement.Type, procurement.Deadline);

        // Уникальные контрагенты закупки: вложения группируются по имени контрагента, датой подачи
        // считается самое раннее сохранение файла. У вложений письма-объявления контрагента нет
        // (Contractor == null), поэтому в отчёт они не попадают.
        var attachments = await dbContext.Attachments
            .AsNoTracking()
            .Where(attachment => attachment.ProcurementId == procurement.Id && attachment.Contractor != null)
            .Select(attachment => new { attachment.Contractor, attachment.SavedAt })
            .ToListAsync(cancellationToken);

        List<ContractorProposal> proposals = attachments
            .Where(attachment => !string.IsNullOrWhiteSpace(attachment.Contractor))
            .GroupBy(attachment => attachment.Contractor!.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(group => new ContractorProposal(group.Key, group.Min(item => item.SavedAt)))
            .OrderBy(proposal => proposal.SubmittedAt)
            .ThenBy(proposal => proposal.Contractor, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Папка закупки: {RootPath}/{Год}/{Номер}/ (ТЗ §3.3.1). Год берётся из номера закупки,
        // а если его нет — из текущего времени поставщика времени.
        string procurementFolder = Path.Combine(
            reportingOptions.Value.RootPath,
            ResolveYear(procurement.Number, now.Year),
            SanitizePathSegment(procurement.Number));

        Directory.CreateDirectory(procurementFolder);

        string reportPath = Path.Combine(procurementFolder, ReportFileName);

        // Генерация PDF по макету «Итоги торгов» (ТЗ §3.3.1).
        GenerateReportPdf(procurement, proposals, reportPath, now);

        logger.LogInformation(
            "Итоговый отчёт по закупке {ProcurementNumber} сохранён по пути {ReportPath} (Контрагентов в отчёте: {ContractorCount}).",
            procurement.Number, reportPath, proposals.Count);

        // Запись в таблицу reports (ТЗ §8): повторный запуск обновляет существующую запись.
        await UpsertReportAsync(dbContext, procurement.Number, reportPath, now, cancellationToken);

        // Смена состояния закупки: Open -> Reported (ТЗ §8). Выполняется одним UPDATE,
        // поэтому запись не попадёт в выборку следующего запуска.
        int affectedRows = await dbContext.Procurements
            .Where(entity => entity.Id == procurement.Id && entity.State == OpenState)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(entity => entity.State, ReportedState)
                    .SetProperty(entity => entity.UpdatedAt, now),
                cancellationToken);

        logger.LogInformation(
            "Закупка {ProcurementNumber} переведена в состояние {State} (Обновлено записей: {AffectedRows}).",
            procurement.Number, ReportedState, affectedRows);
    }

    /// <summary>
    /// Сведения о предложении контрагента для таблицы отчёта.
    /// </summary>
    /// <param name="Contractor">Имя компании-контрагента.</param>
    /// <param name="SubmittedAt">Дата подачи предложения (UTC).</param>
    private sealed record ContractorProposal(string Contractor, DateTime SubmittedAt);

    /// <summary>
    /// Формирует PDF-отчёт по макету «Итоги торгов» и сохраняет его по указанному пути:
    /// заголовок с номером закупки, тип торгов, ответственное лицо, даты объявления и подачи заявок,
    /// таблица «Предложения контрагентов» и футер со временем генерации отчёта.
    /// Шрифт — Lato (поддерживает кириллицу).
    /// </summary>
    /// <param name="procurement">Данные закупки.</param>
    /// <param name="proposals">Уникальные контрагенты с датами подачи предложений.</param>
    /// <param name="reportPath">Полный путь, по которому сохраняется PDF-отчёт.</param>
    /// <param name="now">Текущее время (UTC) для футера «Отчёт сформирован».</param>
    private static void GenerateReportPdf(
        ProcurementEntity procurement,
        IReadOnlyList<ContractorProposal> proposals,
        string reportPath,
        DateTime now)
    {
        string generatedAt = now.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);
        string typeDisplayName = ResolveTypeDisplayName(procurement.Type);

        string responsible = string.IsNullOrWhiteSpace(procurement.Responsible)
            ? "не указан"
            : procurement.Responsible;

        string createdAt = procurement.CreatedAt.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);

        string deadline = procurement.Deadline.HasValue
            ? procurement.Deadline.Value.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)
            : "не указан";

        Document.Create(document =>
        {
            document.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(40);

                // Lato гарантированно содержит кириллицу и доступен в Windows.
                // В QuestPDF 2026.9+ класс Fonts устарел: имя шрифта задаётся строкой.
                page.DefaultTextStyle(style => style.FontFamily("Lato").FontSize(11));

                page.Header().Column(column =>
                {
                    column.Item()
                        .Text($"Итоги торгов №{procurement.Number}.")
                        .FontSize(18)
                        .Bold();

                    column.Item().PaddingTop(10)
                        .Text($"Тип торгов: {typeDisplayName}")
                        .FontSize(11);

                    column.Item()
                        .Text($"Ответственное лицо: {responsible}")
                        .FontSize(11);

                    column.Item()
                        .Text($"Дата объявления: {createdAt}")
                        .FontSize(11);

                    column.Item()
                        .Text($"Срок подачи заявок: {deadline}")
                        .FontSize(11);
                });

                page.Content().PaddingVertical(15).Column(column =>
                {
                    column.Item().Text("Предложения контрагентов").Bold().FontSize(12);

                    if (proposals.Count == 0)
                    {
                        column.Item().PaddingTop(5).Text("Предложения отсутствуют").Italic();
                        return;
                    }

                    column.Item().PaddingTop(5).Table(table =>
                    {
                        table.ColumnsDefinition(columns =>
                        {
                            columns.ConstantColumn(30);
                            columns.RelativeColumn(3);
                            columns.RelativeColumn(2);
                        });

                        table.Header(header =>
                        {
                            header.Cell().Element(HeaderCell).Text("№");
                            header.Cell().Element(HeaderCell).Text("Имя компании");
                            header.Cell().Element(HeaderCell).Text("Дата подачи");
                        });

                        for (int index = 0; index < proposals.Count; index++)
                        {
                            ContractorProposal proposal = proposals[index];

                            table.Cell().Element(BodyCell).Text((index + 1).ToString(CultureInfo.InvariantCulture));
                            table.Cell().Element(BodyCell).Text(proposal.Contractor);
                            table.Cell().Element(BodyCell)
                                .Text(proposal.SubmittedAt.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture));
                        }
                    });
                });

                page.Footer().Row(row =>
                {
                    row.RelativeItem().AlignLeft().Text(text =>
                    {
                        text.Span("Отчёт сформирован (UTC): ");
                        text.Span(generatedAt);
                    });

                    row.ConstantItem(80).AlignRight().Text(text =>
                    {
                        text.CurrentPageNumber();
                        text.Span(" из ");
                        text.TotalPages();
                    });
                });
            });
        }).GeneratePdf(reportPath);
    }

    /// <summary>
    /// Оформление ячейки заголовка таблицы отчёта.
    /// </summary>
    /// <param name="container">Контейнер ячейки.</param>
    /// <returns>Контейнер с применённым оформлением.</returns>
    private static IContainer HeaderCell(IContainer container) => container
        .Background(Colors.Grey.Lighten3)
        .BorderBottom(1)
        .BorderColor(Colors.Grey.Darken1)
        .PaddingVertical(4)
        .PaddingHorizontal(3)
        .DefaultTextStyle(style => style.SemiBold());

    /// <summary>
    /// Оформление ячейки с данными таблицы отчёта.
    /// </summary>
    /// <param name="container">Контейнер ячейки.</param>
    /// <returns>Контейнер с применённым оформлением.</returns>
    private static IContainer BodyCell(IContainer container) => container
        .BorderBottom(1)
        .BorderColor(Colors.Grey.Lighten2)
        .PaddingVertical(4)
        .PaddingHorizontal(3);

    /// <summary>
    /// Приводит технический тип закупки к отображаемому в отчёте значению:
    /// <c>Primary</c> → «Закупка», <c>Rebooking</c> → «Переторжка» (ТЗ §3.2.3).
    /// </summary>
    /// <param name="type">Тип закупки из БД.</param>
    /// <returns>Отображаемое название типа торгов.</returns>
    private static string ResolveTypeDisplayName(string? type) =>
        string.Equals(type, RebookingType, StringComparison.OrdinalIgnoreCase)
            ? "Переторжка"
            : "Закупка";

    /// <summary>
    /// Сохраняет либо обновляет запись об отчёте в таблице <c>reports</c> (ТЗ §8).
    /// </summary>
    /// <param name="dbContext">Контекст базы данных.</param>
    /// <param name="procurementNumber">Номер закупки.</param>
    /// <param name="reportPath">Путь к сформированному PDF-отчёту.</param>
    /// <param name="generatedAt">Время генерации отчёта (UTC), записываемое в таблицу <c>reports</c>.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    private static async Task UpsertReportAsync(
        ProcurementDbContext dbContext,
        string procurementNumber,
        string reportPath,
        DateTime generatedAt,
        CancellationToken cancellationToken)
    {
        ReportEntity? existing = await dbContext.Reports
            .FirstOrDefaultAsync(report => report.ProcurementNumber == procurementNumber, cancellationToken);

        if (existing is not null)
        {
            existing.ReportPath = reportPath;
            existing.GeneratedAt = generatedAt;
        }
        else
        {
            dbContext.Reports.Add(new ReportEntity
            {
                ProcurementNumber = procurementNumber,
                ReportPath = reportPath,
                GeneratedAt = generatedAt
            });
        }

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Определяет год закупки. Если в номере присутствует год (например, <c>ЗК-2024-00123</c>),
    /// берётся он; иначе используется текущий год (UTC) из поставщика времени.
    /// </summary>
    /// <param name="procurementNumber">Номер закупки.</param>
    /// <param name="currentYear">Текущий год (UTC) — запасной вариант, если в номере нет года.</param>
    /// <returns>Год в виде строки из четырёх цифр.</returns>
    private static string ResolveYear(string procurementNumber, int currentYear)
    {
        Match match = YearRegex().Match(procurementNumber);
        return match.Success ? match.Value : currentYear.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Очищает сегмент пути от недопустимых символов, чтобы избежать ошибок при создании каталогов.
    /// </summary>
    /// <param name="segment">Исходный сегмент пути (номер закупки).</param>
    /// <returns>Безопасный сегмент пути.</returns>
    private static string SanitizePathSegment(string segment)
    {
        if (string.IsNullOrWhiteSpace(segment))
            return "_";

        char[] invalidChars = Path.GetInvalidFileNameChars();
        string cleaned = string.Concat(
                segment.Select(symbol => invalidChars.Contains(symbol) ? '_' : symbol))
            .Trim();

        return string.IsNullOrEmpty(cleaned)
            ? "_"
            : cleaned;
    }

    /// <summary>
    /// Регулярное выражение для извлечения года (19xx/20xx) из номера закупки.
    /// </summary>
    [GeneratedRegex(@"\b(?:19|20)\d{2}\b")]
    private static partial Regex YearRegex();
}
