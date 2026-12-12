namespace Storage.Worker.Configuration;

/// <summary>
/// Настройки обработки закупок (секция "Procurement" в конфигурации, ТЗ §6, §7.2).
/// Выносят в конфигурацию жёстко закодированные ранее регулярные выражения и ключевые слова.
/// </summary>
public class ProcurementSettings
{
    /// <summary>
    /// Регулярное выражение для извлечения номера закупки из текста (темы письма и/или PDF).
    /// По умолчанию — шаблон вида <c>ЗК-2024-00123</c> из ТЗ §6.
    /// </summary>
    public required string NumberRegex { get; set; }

    /// <summary>
    /// Источники, из которых извлекается номер закупки (например, <c>Subject</c>, <c>Pdf</c>).
    /// Используется обработчиком для выбора приоритета источников (ТЗ §6).
    /// </summary>
    public required List<string> NumberSources { get; set; }

    /// <summary>
    /// Ключевое слово, по наличию которого в теме письма определяется переторжка (ТЗ §3.2.3, §7.1, §7.2).
    /// </summary>
    public required string RebookingKeyword { get; set; }
}
