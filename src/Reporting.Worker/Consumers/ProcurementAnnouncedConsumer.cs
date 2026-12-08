using System.Globalization;
using System.Text.RegularExpressions;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Procurement.Shared.Messages;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using Reporting.Worker.Configuration;
using Reporting.Worker.Data;
using Reporting.Worker.Data.Entities;

namespace Reporting.Worker.Consumers;

/// <summary>
/// Обработчик (консьюмер) события <see cref="ProcurementAnnounced"/>.
/// Формирует итоговый PDF-отчёт по закупке (ТЗ §3.3.1): собирает список файлов из папки закупки
/// <c>{RootPath}/{Год}/{Номер}/</c>, генерирует PDF через QuestPDF, сохраняет его в корень папки закупки
/// (<c>report.pdf</c>) и фиксирует запись в таблице <c>reports</c>.
/// </summary>
/// <param name="logger">Логгер.</param>
/// <param name="dbContext">Контекст базы данных отчётов.</param>
/// <param name="reportingOptions">Настройки Reporting.Worker (корневой путь хранилища).</param>
public partial class ProcurementAnnouncedConsumer(
    ILogger<ProcurementAnnouncedConsumer> logger,
    ReportingDbContext dbContext,
    IOptions<ReportingSettings> reportingOptions) : IConsumer<ProcurementAnnounced>
{
    /// <summary>
    /// Имя файла итогового отчёта в корне папки закупки.
    /// </summary>
    private const string ReportFileName = "report.pdf";

    /// <inheritdoc />
    /// <remarks>
    /// Ошибки генерации PDF или записи в БД не перехватываются: они всплывают наверх,
    /// чтобы MassTransit выполнил retry, а при исчерпании попыток сообщение ушло в DLQ (ТЗ §4.2).
    /// </remarks>
    public async Task Consume(ConsumeContext<ProcurementAnnounced> context)
    {
        ProcurementAnnounced message = context.Message;

        using (Serilog.Context.LogContext.PushProperty(
            "CorrelationId",
            string.IsNullOrWhiteSpace(message.CorrelationId) ? message.ProcurementNumber : message.CorrelationId))
        {
            logger.LogInformation(
                "Получено событие {EventName} по закупке {ProcurementNumber}. Формирование итогового отчёта...",
                nameof(ProcurementAnnounced), message.ProcurementNumber);

            if (string.IsNullOrWhiteSpace(reportingOptions.Value.RootPath))
            {
                throw new InvalidOperationException("Не задан корневой путь хранилища 'Reporting:RootPath'.");
            }

            // Папка закупки: {RootPath}/{Год}/{Номер}/ (ТЗ §3.3.1). Год берётся из номера закупки.
            string year = ResolveYear(message.ProcurementNumber);
            string procurementFolder = Path.Combine(
                reportingOptions.Value.RootPath,
                year,
                SanitizePathSegment(message.ProcurementNumber));

            // Идемпотентность (ТЗ §4.1): если отчёт по закупке уже сформирован и файл на месте,
            // повторная доставка события не приводит к повторной генерации PDF. Проверка выполняется
            // ДО создания каталога, обхода файлов и генерации, чтобы не делать лишней работы.
            bool alreadyReported = await dbContext.Reports.AnyAsync(
                report => report.ProcurementNumber == message.ProcurementNumber,
                context.CancellationToken);

            if (alreadyReported && File.Exists(Path.Combine(procurementFolder, ReportFileName)))
            {
                logger.LogInformation(
                    "Отчёт по закупке {ProcurementNumber} уже сформирован. Пропускаем.",
                    message.ProcurementNumber);
                return;
            }

            // На этапе объявления папка закупки уже должна существовать (вложения сохранены Storage.Worker),
            // но создаём её на всякий случай, чтобы отчёт всегда было куда положить.
            Directory.CreateDirectory(procurementFolder);

            // Собираем список файлов закупки (рекурсивно, включая подпапки контрагентов и «Переторжка»).
            IReadOnlyList<ProcurementFileInfo> files = CollectFiles(procurementFolder);

            string reportPath = Path.Combine(procurementFolder, ReportFileName);

            // Генерация PDF-отчёта (ТЗ §3.3.1).
            GenerateReportPdf(message, files, reportPath);

            logger.LogInformation(
                "Итоговый отчёт по закупке {ProcurementNumber} сохранён по пути {ReportPath} (Файлов в отчёте: {FileCount}).",
                message.ProcurementNumber, reportPath, files.Count);

            // Сохранение записи в таблице reports (идемпотентно по номеру закупки, ТЗ §8).
            await UpsertReportAsync(message.ProcurementNumber, reportPath, context.CancellationToken);
        }
    }

    /// <summary>
    /// Сведения о файле закупки для формирования отчёта.
    /// </summary>
    /// <param name="RelativePath">Путь файла относительно корня папки закупки.</param>
    /// <param name="SizeBytes">Размер файла в байтах.</param>
    /// <param name="ModifiedAt">Дата и время последнего изменения файла.</param>
    private sealed record ProcurementFileInfo(string RelativePath, long SizeBytes, DateTime ModifiedAt);

    /// <summary>
    /// Рекурсивно собирает файлы папки закупки, исключая сам файл отчёта (<c>report.pdf</c>),
    /// чтобы при повторной генерации отчёт не включал сам себя.
    /// </summary>
    /// <param name="folder">Корневая папка закупки.</param>
    /// <returns>Список файлов с относительным путём, размером и датой изменения, отсортированный по пути.</returns>
    private static IReadOnlyList<ProcurementFileInfo> CollectFiles(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return [];
        }

        List<ProcurementFileInfo> files = [];

        foreach (string filePath in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            // Исключаем сам отчёт, иначе при повторной генерации он попадёт в список файлов закупки.
            if (string.Equals(
                    Path.GetFileName(filePath),
                    ReportFileName,
                    StringComparison.OrdinalIgnoreCase)
                && string.Equals(
                    Path.GetDirectoryName(Path.GetFullPath(filePath)),
                    Path.GetFullPath(folder),
                    StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var fileInfo = new FileInfo(filePath);
            files.Add(new ProcurementFileInfo(
                Path.GetRelativePath(folder, filePath),
                fileInfo.Length,
                fileInfo.LastWriteTime));
        }

        return files
            .OrderBy(file => file.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Формирует PDF-отчёт по закупке через QuestPDF и сохраняет его по указанному пути.
    /// Содержит заголовок «Итоги закупки {Номер}», срок подачи заявок, дату генерации
    /// и таблицу файлов закупки (ТЗ §3.3.1).
    /// </summary>
    /// <param name="message">Событие с данными закупки.</param>
    /// <param name="files">Список файлов закупки.</param>
    /// <param name="reportPath">Полный путь, по которому сохраняется PDF-отчёт.</param>
    private static void GenerateReportPdf(
        ProcurementAnnounced message,
        IReadOnlyList<ProcurementFileInfo> files,
        string reportPath)
    {
        Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(40);
                page.DefaultTextStyle(style => style.FontSize(11));

                page.Header().Column(column =>
                {
                    column.Item()
                        .Text($"Итоги закупки {message.ProcurementNumber}")
                        .FontSize(18)
                        .Bold();

                    string deadline = message.Deadline.HasValue
                        ? message.Deadline.Value.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)
                        : "не указан";

                    column.Item()
                        .Text($"Срок подачи заявок: {deadline}")
                        .FontSize(11);

                    column.Item()
                        .Text($"Отчёт сформирован (UTC): {DateTime.UtcNow.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture)}")
                        .FontSize(10)
                        .FontColor(Colors.Grey.Darken1);
                });

                page.Content().PaddingVertical(15).Column(column =>
                {
                    column.Item().Text("Файлы закупки").Bold().FontSize(12);

                    if (files.Count == 0)
                    {
                        column.Item().PaddingTop(5).Text("Файлы отсутствуют").Italic();
                        return;
                    }

                    column.Item().PaddingTop(5).Table(table =>
                    {
                        table.ColumnsDefinition(columns =>
                        {
                            columns.RelativeColumn(4);
                            columns.RelativeColumn(2);
                            columns.RelativeColumn(2);
                        });

                        table.Header(header =>
                        {
                            header.Cell().Text("Файл").Bold();
                            header.Cell().Text("Размер (КБ)").Bold();
                            header.Cell().Text("Изменён").Bold();
                        });

                        foreach (ProcurementFileInfo file in files)
                        {
                            table.Cell().Text(file.RelativePath);
                            table.Cell().Text((file.SizeBytes / 1024.0).ToString("0.#", CultureInfo.InvariantCulture));
                            table.Cell().Text(file.ModifiedAt.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture));
                        }
                    });
                });

                page.Footer().AlignCenter().Text(text =>
                {
                    text.Span("Страница ");
                    text.CurrentPageNumber();
                    text.Span(" из ");
                    text.TotalPages();
                });
            });
        }).GeneratePdf(reportPath);
    }

    /// <summary>
    /// Сохраняет либо обновляет запись об отчёте в таблице <c>reports</c> (ТЗ §8).
    /// Повторная генерация отчёта по той же закупке не создаёт дубликат записи, а обновляет её.
    /// </summary>
    /// <param name="procurementNumber">Номер закупки.</param>
    /// <param name="reportPath">Путь к сгенерированному PDF-отчёту.</param>
    /// <param name="ct">Токен отмены операции.</param>
    private async Task UpsertReportAsync(string procurementNumber, string reportPath, CancellationToken ct)
    {
        ReportEntity? existing = await dbContext.Reports
            .FirstOrDefaultAsync(r => r.ProcurementNumber == procurementNumber, ct);

        if (existing is not null)
        {
            existing.ReportPath = reportPath;
            existing.GeneratedAt = DateTime.UtcNow;
        }
        else
        {
            dbContext.Reports.Add(new ReportEntity
            {
                ProcurementNumber = procurementNumber,
                ReportPath = reportPath,
                GeneratedAt = DateTime.UtcNow
            });
        }

        await dbContext.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Определяет год закупки. Если в номере присутствует год (например, <c>ЗК-2024-00123</c>),
    /// берётся он; иначе используется текущий год (UTC).
    /// </summary>
    /// <param name="procurementNumber">Номер закупки.</param>
    /// <returns>Год в виде строки из четырёх цифр.</returns>
    private static string ResolveYear(string procurementNumber)
    {
        Match match = YearRegex().Match(procurementNumber);
        return match.Success ? match.Value : DateTime.UtcNow.Year.ToString();
    }

    /// <summary>
    /// Очищает сегмент пути от недопустимых символов, чтобы избежать ошибок при создании каталогов.
    /// </summary>
    /// <param name="segment">Исходный сегмент пути (номер закупки).</param>
    /// <returns>Безопасный сегмент пути.</returns>
    private static string SanitizePathSegment(string segment)
    {
        if (string.IsNullOrWhiteSpace(segment)) return "_";
        char[] invalidChars = Path.GetInvalidFileNameChars();
        string cleaned = string.Concat(segment.Select(c => invalidChars.Contains(c) ? '_' : c)).Trim();
        return string.IsNullOrEmpty(cleaned) ? "_" : cleaned;
    }

    /// <summary>
    /// Регулярное выражение для извлечения года (19xx/20xx) из номера закупки.
    /// </summary>
    [GeneratedRegex(@"\b(?:19|20)\d{2}\b")]
    private static partial Regex YearRegex();
}
