using System.Globalization;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Procurement.Data;
using Procurement.Data.Entities;
using Procurement.Shared.Messages;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using Reporting.Worker.Configuration;

namespace Reporting.Worker.Services;

/// <summary>
/// Реализация сервиса ежедневного дайджеста (ТЗ §3.3.2, §3.3.3).
/// Закупки считаются завершёнными, если они переведены в состояние <c>Reported</c>
/// и их <c>UpdatedAt</c> попадает в окно <c>Reporting:Digest:WindowHours</c>.
/// </summary>
/// <param name="dbContext">Контекст базы данных (scoped).</param>
/// <param name="reportingOptions">Настройки Reporting.Worker.</param>
/// <param name="publishEndpoint">Публикация события <see cref="DigestReady"/>.</param>
/// <param name="timeProvider">
/// Поставщик текущего времени (UTC). В приложении — <see cref="TimeProvider.System"/>,
/// в тестах — <c>FakeTimeProvider</c> для симуляции нескольких дней работы.
/// </param>
/// <param name="logger">Логгер.</param>
public class DigestService(
    ProcurementDbContext dbContext,
    IOptions<ReportingSettings> reportingOptions,
    IPublishEndpoint publishEndpoint,
    TimeProvider timeProvider,
    ILogger<DigestService> logger) : IDigestService
{
    /// <summary>Состояние закупки после формирования итогового отчёта (ТЗ §8).</summary>
    private const string ReportedState = "Reported";

    /// <summary>Тип закупки «переторжка» (ТЗ §7.1).</summary>
    private const string RebookingType = "Rebooking";

    /// <summary>Каталог дайджестов внутри корневого пути хранилища.</summary>
    private const string DigestFolderName = "digests";

    /// <summary>Окно агрегации по умолчанию, если конфигурация задаёт неположительное значение.</summary>
    private const int DefaultWindowHours = 24;

    /// <inheritdoc />
    public async Task<string?> RunAsync(CancellationToken cancellationToken = default)
    {
        ReportingSettings settings = reportingOptions.Value;

        if (string.IsNullOrWhiteSpace(settings.RootPath))
            throw new InvalidOperationException("Не задан корневой путь хранилища 'Reporting:RootPath'.");

        int windowHours = settings.Digest.WindowHours > 0 ? settings.Digest.WindowHours : DefaultWindowHours;
        DateTime now = timeProvider.GetUtcNow().UtcDateTime;
        DateTime windowStart = now.AddHours(-windowHours);
        DateOnly digestDate = DateOnly.FromDateTime(now);
        string correlationId = $"digest-{digestDate:yyyy-MM-dd}";

        using IDisposable logScope = Serilog.Context.LogContext.PushProperty("CorrelationId", correlationId);

        List<ProcurementEntity> procurements = await dbContext.Procurements
            .AsNoTracking()
            .Where(procurement => procurement.State == ReportedState && procurement.UpdatedAt >= windowStart)
            .OrderBy(procurement => procurement.Number)
            .ToListAsync(cancellationToken);

        if (procurements.Count == 0)
        {
            logger.LogInformation(
                "Завершённых закупок за последние {WindowHours} ч (с {WindowStart:dd.MM.yyyy HH:mm}) не найдено. "
                + "Дайджест за {DigestDate:dd.MM.yyyy} не формируется.",
                windowHours, windowStart, digestDate);

            return null;
        }

        List<DigestRow> rows = await BuildRowsAsync(procurements, cancellationToken);

        string digestDirectory = Path.Combine(settings.RootPath, DigestFolderName);
        Directory.CreateDirectory(digestDirectory);

        string digestPath = Path.Combine(digestDirectory, $"{digestDate:yyyy-MM-dd}.pdf");

        GenerateDigestPdf(digestDate, rows, digestPath, now);

        string formattedDate = digestDate.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
        string subject = $"Дайджест закупок за {formattedDate}";
        string body = $"Уважаемые коллеги, за {formattedDate} были завершены {rows.Count} торгов. "
                      + "С их описанием можно ознакомиться во вложении.";

        logger.LogInformation(
            "Дайджест за {DigestDate:dd.MM.yyyy} сформирован: {DigestPath} (Закупок: {ProcurementCount}).",
            digestDate, digestPath, rows.Count);

        if (settings.Digest.Recipients.Count == 0)
        {
            logger.LogWarning(
                "Список получателей 'Reporting:Digest:Recipients' пуст: дайджест {DigestPath} сформирован без адресатов.",
                digestPath);
        }

        await publishEndpoint.Publish(new DigestReady
        {
            DigestPath = digestPath,
            DigestDate = digestDate,
            Recipients = [.. settings.Digest.Recipients],
            Subject = subject,
            Body = body,
            OccurredAt = now,
            CorrelationId = correlationId
        }, cancellationToken);

        logger.LogInformation(
            "Событие {EventType} опубликовано: тема «{Subject}», получателей {RecipientCount}.",
            nameof(DigestReady), subject, settings.Digest.Recipients.Count);

        return digestPath;
    }

    /// <summary>
    /// Формирует строки таблицы дайджеста: номер по порядку, номер закупки, отображаемый тип
    /// и количество предложений (уникальные контрагенты).
    /// </summary>
    /// <param name="procurements">Закупки, попавшие в окно дайджеста.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Строки таблицы дайджеста.</returns>
    private async Task<List<DigestRow>> BuildRowsAsync(
        List<ProcurementEntity> procurements,
        CancellationToken cancellationToken)
    {
        Guid[] procurementIds = procurements.Select(procurement => procurement.Id).ToArray();

        var attachments = await dbContext.Attachments
            .AsNoTracking()
            .Where(attachment => attachment.ProcurementId != null
                                 && procurementIds.Contains(attachment.ProcurementId.Value)
                                 && attachment.Contractor != null)
            .Select(attachment => new { attachment.ProcurementId, attachment.Contractor })
            .ToListAsync(cancellationToken);

        Dictionary<Guid, int> proposalCounts = attachments
            .Where(attachment => !string.IsNullOrWhiteSpace(attachment.Contractor))
            .GroupBy(attachment => attachment.ProcurementId!.Value)
            .ToDictionary(
                group => group.Key,
                group => group.Select(attachment => attachment.Contractor!.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Count());

        return procurements
            .Select((procurement, index) => new DigestRow(
                index + 1,
                procurement.Number,
                ResolveTypeDisplayName(procurement.Type),
                proposalCounts.TryGetValue(procurement.Id, out int count) ? count : 0))
            .ToList();
    }

    /// <summary>
    /// Строка таблицы дайджеста.
    /// </summary>
    /// <param name="Index">Номер по порядку.</param>
    /// <param name="ProcurementNumber">Номер закупки.</param>
    /// <param name="TypeDisplayName">Отображаемый тип закупки.</param>
    /// <param name="ProposalCount">Количество предложений (уникальные контрагенты).</param>
    private sealed record DigestRow(int Index, string ProcurementNumber, string TypeDisplayName, int ProposalCount);

    /// <summary>
    /// Генерирует PDF-дайджест: блок 1 — информация о дне (дата и количество завершённых торгов),
    /// блок 2 — таблица закупок. Шрифт — Lato (поддерживает кириллицу).
    /// </summary>
    /// <param name="digestDate">Дата дайджеста.</param>
    /// <param name="rows">Строки таблицы.</param>
    /// <param name="digestPath">Полный путь сохранения PDF.</param>
    /// <param name="now">Текущее время (UTC) для футера «Дайджест сформирован».</param>
    private static void GenerateDigestPdf(DateOnly digestDate, IReadOnlyList<DigestRow> rows, string digestPath, DateTime now)
    {
        string formattedDate = digestDate.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
        string generatedAt = now.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);

        Document.Create(document =>
        {
            document.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(40);
                page.DefaultTextStyle(style => style.FontFamily("Lato").FontSize(11));

                page.Header().Column(column =>
                {
                    column.Item().Text($"Дайджест закупок за {formattedDate}").FontSize(18).Bold();
                    column.Item().PaddingTop(10).Text("Информация о дне").Bold().FontSize(12);
                    column.Item().Text($"Дата: {formattedDate}");
                    column.Item().Text($"Количество завершённых торгов: {rows.Count}");
                });

                page.Content().PaddingVertical(15).Column(column =>
                {
                    column.Item().Text("Завершённые торги").Bold().FontSize(12);

                    column.Item().PaddingTop(5).Table(table =>
                    {
                        table.ColumnsDefinition(columns =>
                        {
                            columns.ConstantColumn(45);
                            columns.RelativeColumn(2);
                            columns.RelativeColumn(2);
                            columns.RelativeColumn(2);
                        });

                        table.Header(header =>
                        {
                            header.Cell().Element(HeaderCell).Text("№ п/п");
                            header.Cell().Element(HeaderCell).Text("№ закупки");
                            header.Cell().Element(HeaderCell).Text("Тип закупки");
                            header.Cell().Element(HeaderCell).Text("Количество предложений");
                        });

                        foreach (DigestRow row in rows)
                        {
                            table.Cell().Element(BodyCell).Text(row.Index.ToString(CultureInfo.InvariantCulture));
                            table.Cell().Element(BodyCell).Text(row.ProcurementNumber);
                            table.Cell().Element(BodyCell).Text(row.TypeDisplayName);
                            table.Cell().Element(BodyCell)
                                .Text(row.ProposalCount.ToString(CultureInfo.InvariantCulture));
                        }
                    });
                });

                page.Footer().Row(row =>
                {
                    row.RelativeItem().AlignLeft().Text(text =>
                    {
                        text.Span("Дайджест сформирован (UTC): ");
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
        }).GeneratePdf(digestPath);
    }

    /// <summary>
    /// Оформление ячейки заголовка таблицы дайджеста.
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
    /// Оформление ячейки с данными таблицы дайджеста.
    /// </summary>
    /// <param name="container">Контейнер ячейки.</param>
    /// <returns>Контейнер с применённым оформлением.</returns>
    private static IContainer BodyCell(IContainer container) => container
        .BorderBottom(1)
        .BorderColor(Colors.Grey.Lighten2)
        .PaddingVertical(4)
        .PaddingHorizontal(3);

    /// <summary>
    /// Приводит технический тип закупки к отображаемому значению:
    /// <c>Primary</c> → «Закупка», <c>Rebooking</c> → «Переторжка» (ТЗ §7.1).
    /// </summary>
    /// <param name="type">Тип закупки из БД.</param>
    /// <returns>Отображаемое название типа закупки.</returns>
    private static string ResolveTypeDisplayName(string? type) =>
        string.Equals(type, RebookingType, StringComparison.OrdinalIgnoreCase)
            ? "Переторжка"
            : "Закупка";
}
