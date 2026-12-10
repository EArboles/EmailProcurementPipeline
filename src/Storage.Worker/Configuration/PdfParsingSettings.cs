namespace Storage.Worker.Configuration;

/// <summary>
/// Настройки парсинга PDF-документов (секция "PdfParsing" в конфигурации, ТЗ §6).
/// </summary>
public class PdfParsingSettings
{
    /// <summary>
    /// Список шаблонов извлечения данных. Шаблоны применяются по порядку:
    /// используется первый шаблон, который дал все обязательные поля (номер и ответственный).
    /// </summary>
    public List<PdfParsingTemplate> Templates { get; set; } = [];

    /// <summary>
    /// Ключевое слово, по наличию которого в тексте документа определяется переторжка (ТЗ §3.2.1, §7.1).
    /// Если значение пустое, тип закупки всегда считается первичным.
    /// </summary>
    public string RebookingKeyword { get; set; } = "Переторжка";

    /// <summary>
    /// Стратегия при отсутствии совпадений по всем шаблонам (ТЗ §6, §4.2):
    /// <list type="bullet">
    /// <item><c>Dlq</c> — парсер выбрасывает <see cref="InvalidOperationException"/>,
    /// чтобы MassTransit выполнил retry и отправил сообщение в DLQ;</item>
    /// <item><c>Ignore</c> — парсер возвращает результат со статусом <c>NoDataFound</c>,
    /// и решение принимает вызывающий код (например, берёт номер из темы письма).</item>
    /// </list>
    /// Неизвестное значение трактуется как <c>Ignore</c> с предупреждением в логе.
    /// </summary>
    public string FallbackOnNoMatch { get; set; } = "Dlq";
}

/// <summary>
/// Шаблон (профиль документа) для извлечения данных о закупке из PDF.
/// </summary>
public class PdfParsingTemplate
{
    /// <summary>
    /// Имя шаблона (используется в логах для диагностики).
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Набор полей шаблона: ключ — имя поля (<c>Number</c>, <c>Responsible</c>, <c>Deadline</c>),
    /// значение — конфигурация регулярного выражения для этого поля.
    /// </summary>
    public Dictionary<string, PdfFieldPattern> Fields { get; set; } = [];
}

/// <summary>
/// Конфигурация регулярного выражения для извлечения одного поля из текста PDF.
/// </summary>
public class PdfFieldPattern
{
    /// <summary>
    /// Регулярное выражение. Значение поля берётся из именованной группы <c>value</c>,
    /// если она есть, иначе — из первой группы, иначе — из всего совпадения.
    /// </summary>
    public string Regex { get; set; } = string.Empty;
}
