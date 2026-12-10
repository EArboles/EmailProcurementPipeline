using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using Storage.Worker.Configuration;
using Storage.Worker.Models;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace Storage.Worker.Services;

/// <summary>
/// Реализация <see cref="IPdfParserService"/> на базе PdfPig и конфигурируемых шаблонов регулярных выражений.
/// </summary>
/// <param name="options">Настройки парсинга PDF (шаблоны regex, ключевое слово переторжки).</param>
/// <param name="logger">Логгер.</param>
public sealed class PdfParserService(
    IOptions<PdfParsingSettings> options,
    ILogger<PdfParserService> logger) : IPdfParserService
{
    /// <summary>
    /// Имя поля шаблона с номером закупки.
    /// </summary>
    private const string NumberField = "Number";

    /// <summary>
    /// Имя поля шаблона с ФИО ответственного.
    /// </summary>
    private const string ResponsibleField = "Responsible";

    /// <summary>
    /// Имя поля шаблона со сроком подачи заявок.
    /// </summary>
    private const string DeadlineField = "Deadline";

    /// <summary>
    /// Имя именованной группы регулярного выражения, из которой берётся значение поля (ТЗ §6).
    /// </summary>
    private const string ValueGroupName = "value";

    /// <summary>
    /// Форматы, в которых распознаётся срок подачи заявок.
    /// </summary>
    private static readonly string[] DeadlineFormats = ["dd.MM.yyyy", "yyyy-MM-dd"];

    /// <summary>
    /// Максимальное время выполнения одного регулярного выражения. Защита от «катастрофического»
    /// бэктрекинга, если в конфигурации окажется неудачная регулярка.
    /// </summary>
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Допустимое расхождение Y-координат слов, при котором они считаются одной строкой (в пунктах).
    /// </summary>
    private const double LineYAxisTolerance = 2.0;

    /// <summary>
    /// Стратегия <see cref="PdfParsingSettings.FallbackOnNoMatch"/> «отправить в DLQ» (ТЗ §4.2):
    /// при отсутствии данных парсер выбрасывает исключение, чтобы MassTransit выполнил retry и затем
    /// переместил сообщение в очередь ошибок для ручного разбора.
    /// </summary>
    private const string FallbackDlq = "Dlq";

    /// <summary>
    /// Стратегия <see cref="PdfParsingSettings.FallbackOnNoMatch"/> «игнорировать» (ТЗ §4.2):
    /// при отсутствии данных парсер возвращает <see cref="ParseStatus.NoDataFound"/>,
    /// а решение о дальнейшей судьбе письма принимает вызывающий код.
    /// </summary>
    private const string FallbackIgnore = "Ignore";

    /// <inheritdoc />
    public Task<ParseResult> ParseAsync(byte[] pdfContent, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Пустое или отсутствующее содержимое — это недействительный документ, а не ошибка бизнес-логики.
        if (pdfContent is null || pdfContent.Length == 0)
        {
            logger.LogWarning("Передан пустой PDF-документ. Парсинг невозможен.");
            return Task.FromResult(ParseResult.InvalidDocument("PDF-документ пуст: текст извлечь невозможно."));
        }

        (string? text, string? error) = ExtractText(pdfContent, cancellationToken);

        if (text is null)
        {
            logger.LogWarning("Текст из PDF-документа не извлечён: {Reason}.", error);
            return Task.FromResult(ParseResult.InvalidDocument(error ?? "Не удалось извлечь текст из PDF-документа."));
        }

        return Task.FromResult(ParseText(text));
    }

    /// <summary>
    /// Извлекает текстовое содержимое всех страниц PDF-документа.
    /// </summary>
    /// <param name="pdfContent">Содержимое PDF-файла.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>
    /// Пару «текст / причина неудачи»: при успехе заполнен текст, при неудаче — причина.
    /// </returns>
    private (string? Text, string? Error) ExtractText(byte[] pdfContent, CancellationToken cancellationToken)
    {
        string text;

        try
        {
            using PdfDocument document = PdfDocument.Open(pdfContent);

            // PdfPig работает синхронно, поэтому токен проверяем между страницами.
            List<string> pagesText = new List<string>(document.NumberOfPages);

            foreach (Page page in document.GetPages())
            {
                cancellationToken.ThrowIfCancellationRequested();
                pagesText.Add(ExtractPageText(page));
            }

            text = string.Join("\n", pagesText);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            // Битый или зашифрованный PDF: PdfPig может выбросить исключения разных типов.
            // Транслируем их в статус результата, чтобы вызывающий код сам решил (retry / DLQ).
            logger.LogError(ex, "Ошибка чтения PDF-документа через PdfPig.");
            return (null, $"Не удалось прочитать PDF-документ: файл повреждён или имеет неподдерживаемый формат ({ex.Message}).");
        }

        if (string.IsNullOrWhiteSpace(text))
            return (null, "PDF-документ не содержит текстового слоя (например, отсканирован как изображение).");

        return (text, null);
    }

    /// <summary>
    /// Собирает текстовое содержимое страницы из слов, восстанавливая переносы строк по Y-координате.
    /// Стандартное свойство <c>Page.Text</c> в PdfPig 0.1.9 не разделяет строки, из-за чего соседние
    /// поля документа (например, номер и ответственный) склеиваются и регулярки перестают работать.
    /// </summary>
    /// <param name="page">Страница PDF-документа.</param>
    /// <returns>Текст страницы, где слова разделены пробелами, а строки — переводом строки.</returns>
    private static string ExtractPageText(Page page)
    {
        StringBuilder builder = new StringBuilder();
        double? previousLineTop = null;

        foreach (Word word in page.GetWords())
        {
            if (builder.Length > 0)
            {
                bool isNewLine = previousLineTop.HasValue
                    && Math.Abs(previousLineTop.Value - word.BoundingBox.Top) > LineYAxisTolerance;

                builder.Append(isNewLine ? '\n' : ' ');
            }

            builder.Append(word.Text);
            previousLineTop = word.BoundingBox.Top;
        }

        return builder.ToString();
    }

    /// <summary>
    /// Применяет шаблоны из конфигурации к извлечённому тексту и собирает данные о закупке.
    /// </summary>
    /// <param name="text">Текст PDF-документа.</param>
    /// <returns>
    /// <see cref="ParseResult"/>: данные закупки при успехе либо причина, по которой данные не найдены.
    /// </returns>
    private ParseResult ParseText(string text)
    {
        PdfParsingSettings settings = options.Value;

        if (settings.Templates.Count == 0)
        {
            logger.LogWarning("В конфигурации 'PdfParsing:Templates' нет ни одного шаблона. Парсинг PDF невозможен.");
            return CreateNoDataFoundResult(
                settings,
                "В конфигурации 'PdfParsing:Templates' не задано ни одного шаблона.");
        }

        foreach (PdfParsingTemplate template in settings.Templates)
        {
            string? number = ExtractField(template, NumberField, text);
            string? responsible = ExtractField(template, ResponsibleField, text);

            // Номер и ответственный — обязательные поля (ТЗ §3.2.1).
            // Если шаблон не дал хотя бы одного из них, пробуем следующий шаблон.
            if (string.IsNullOrWhiteSpace(number) || string.IsNullOrWhiteSpace(responsible))
            {
                logger.LogDebug(
                    "Шаблон {TemplateName} не дал обязательных полей (Номер: {HasNumber}, Ответственный: {HasResponsible}).",
                    template.Name, !string.IsNullOrWhiteSpace(number), !string.IsNullOrWhiteSpace(responsible));
                continue;
            }

            string? deadlineValue = ExtractField(template, DeadlineField, text);
            DateOnly? deadline = ParseDeadline(deadlineValue, template.Name);
            ProcurementType type = ResolveType(settings, text);

            ProcurementData data = new()
            {
                Number = number.Trim(),
                Responsible = responsible.Trim(),
                Deadline = deadline,
                Type = type
            };

            logger.LogInformation(
                "Данные закупки извлечены по шаблону {TemplateName} (Номер: {ProcurementNumber}, Ответственный: {Responsible}, Срок: {Deadline}, Тип: {Type}).",
                template.Name, data.Number, data.Responsible, data.Deadline, data.Type);

            return ParseResult.Success(data);
        }

        return CreateNoDataFoundResult(
            settings,
            "В документе не найдены обязательные поля: номер закупки и/или ответственный.");
    }

    /// <summary>
    /// Формирует результат при отсутствии совпадений по всем шаблонам с учётом стратегии
    /// <see cref="PdfParsingSettings.FallbackOnNoMatch"/> (ТЗ §4.2, §6):
    /// <list type="bullet">
    /// <item><c>Dlq</c> — выбрасывается <see cref="InvalidOperationException"/>, чтобы MassTransit
    /// выполнил retry и отправил сообщение в DLQ;</item>
    /// <item><c>Ignore</c> — возвращается <see cref="ParseResult.NoDataFound"/>, и решение принимает вызывающий код;</item>
    /// <item>неизвестное значение — трактуется как <c>Ignore</c> с предупреждением в логе.</item>
    /// </list>
    /// </summary>
    /// <param name="settings">Настройки парсинга PDF.</param>
    /// <param name="reason">Причина, по которой данные не найдены.</param>
    /// <returns>Результат со статусом <see cref="ParseStatus.NoDataFound"/>, если стратегия — <c>Ignore</c>.</returns>
    /// <exception cref="InvalidOperationException">Стратегия — <c>Dlq</c>: сообщение должно уйти в DLQ.</exception>
    private ParseResult CreateNoDataFoundResult(PdfParsingSettings settings, string reason)
    {
        string fallback = settings.FallbackOnNoMatch?.Trim() ?? string.Empty;

        if (string.Equals(fallback, FallbackDlq, StringComparison.OrdinalIgnoreCase))
        {
            logger.LogError(
                "Данные закупки не извлечены ({Reason}). Стратегия 'PdfParsing:FallbackOnNoMatch' = {FallbackOnNoMatch}: сообщение будет отправлено в DLQ.",
                reason, FallbackDlq);

            throw new InvalidOperationException(
                $"Данные закупки не извлечены из PDF-документа: {reason}");
        }

        if (!string.Equals(fallback, FallbackIgnore, StringComparison.OrdinalIgnoreCase))
        {
            logger.LogWarning(
                "Неизвестное значение 'PdfParsing:FallbackOnNoMatch' = {FallbackOnNoMatch}. Применяется стратегия {DefaultFallback}.",
                settings.FallbackOnNoMatch, FallbackIgnore);
        }

        logger.LogWarning(
            "Данные закупки не извлечены ({Reason}). Стратегия 'PdfParsing:FallbackOnNoMatch' = {FallbackOnNoMatch}: возвращается статус {Status}.",
            reason, settings.FallbackOnNoMatch, ParseStatus.NoDataFound);

        return ParseResult.NoDataFound(reason);
    }

    /// <summary>
    /// Извлекает значение одного поля из текста по регулярному выражению шаблона.
    /// </summary>
    /// <param name="template">Шаблон, в котором ищется поле.</param>
    /// <param name="fieldName">Имя поля (например, <see cref="NumberField"/>).</param>
    /// <param name="text">Текст PDF-документа.</param>
    /// <returns>Значение поля или <c>null</c>, если поле не задано, регулярка некорректна или совпадений нет.</returns>
    private string? ExtractField(PdfParsingTemplate template, string fieldName, string text)
    {
        if (!template.Fields.TryGetValue(fieldName, out PdfFieldPattern? pattern)
            || string.IsNullOrWhiteSpace(pattern.Regex))
            return null;

        Match match;

        try
        {
            match = Regex.Match(text, pattern.Regex, RegexOptions.None, RegexTimeout);
        }
        catch (ArgumentException ex)
        {
            // Некорректная регулярка в конфигурации — не роняем обработку, просто пропускаем поле.
            logger.LogError(ex,
                "Некорректное регулярное выражение для поля {FieldName} шаблона {TemplateName}: {Pattern}.",
                fieldName, template.Name, pattern.Regex);
            return null;
        }
        catch (RegexMatchTimeoutException ex)
        {
            logger.LogError(ex,
                "Превышено время выполнения регулярного выражения для поля {FieldName} шаблона {TemplateName}.",
                fieldName, template.Name);
            return null;
        }

        if (!match.Success)
            return null;

        string value = ResolveMatchValue(match);

        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    /// <summary>
    /// Определяет значение поля по результату совпадения: сначала именованная группа <c>value</c>,
    /// затем первая группа, затем всё совпадение.
    /// </summary>
    /// <param name="match">Успешное совпадение регулярного выражения.</param>
    /// <returns>Строковое значение поля.</returns>
    private static string ResolveMatchValue(Match match)
    {
        Group namedGroup = match.Groups[ValueGroupName];

        if (namedGroup.Success)
            return namedGroup.Value;

        return match.Groups.Count > 1 ? match.Groups[1].Value : match.Value;
    }

    /// <summary>
    /// Преобразует строку из регулярки в дату срока подачи заявок.
    /// Срок — это только дата, без времени, поэтому используется <see cref="DateOnly"/>.
    /// Если строка не распознана, возвращается <c>null</c>: срок не входит в обязательные поля
    /// (ТЗ §3.2.1 требует номер и ответственного), поэтому отсутствие срока не отменяет закупку.
    /// </summary>
    /// <param name="value">Строка с датой, извлечённая регуляркой (может быть <c>null</c>).</param>
    /// <param name="templateName">Имя шаблона (для логов).</param>
    /// <returns>Дата срока подачи заявок или <c>null</c>.</returns>
    private DateOnly? ParseDeadline(string? value, string templateName)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        if (DateOnly.TryParseExact(value.Trim(), DeadlineFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly deadline))
            return deadline;

        logger.LogWarning(
            "Не удалось распознать срок подачи заявок '{DeadlineValue}' по шаблону {TemplateName}. Поле будет пустым.",
            value, templateName);

        return null;
    }

    /// <summary>
    /// Определяет тип закупки по наличию ключевого слова переторжки в тексте документа (ТЗ §3.2.1, §7.1).
    /// </summary>
    /// <param name="settings">Настройки парсинга.</param>
    /// <param name="text">Текст PDF-документа.</param>
    /// <returns><see cref="ProcurementType.Rebooking"/>, если ключевое слово найдено; иначе <see cref="ProcurementType.Primary"/>.</returns>
    private static ProcurementType ResolveType(PdfParsingSettings settings, string text) =>
        !string.IsNullOrWhiteSpace(settings.RebookingKeyword)
        && text.Contains(settings.RebookingKeyword, StringComparison.OrdinalIgnoreCase)
            ? ProcurementType.Rebooking
            : ProcurementType.Primary;
}
