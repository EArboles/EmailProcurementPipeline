namespace Storage.Worker.Configuration;

/// <summary>
/// Настройки почты (секция "Mail" в конфигурации, ТЗ §6).
/// Используются для классификации писем по домену отправителя: объявление закупки или отклик контрагента.
/// </summary>
public class MailSettings
{
    /// <summary>
    /// Домен домашней почты (например, <c>home-domain.local</c>).
    /// Письма с этого домена считаются объявлениями закупок (ТЗ §3.2.1), остальные — откликами контрагентов (ТЗ §3.2.2).
    /// Сравнение выполняется без учёта регистра.
    /// </summary>
    public string HomeDomain { get; set; } = string.Empty;

    /// <summary>
    /// Список имён заголовков, по наличию которых письмо распознаётся как автоответ робота
    /// (например, <c>Auto-Submitted</c>, <c>X-Autoreply</c>, <c>X-Auto-Response-Suppress</c>).
    /// Используется для защиты от петли автоответов (ТЗ §3.1.3).
    /// </summary>
    public List<string> AutoReplyHeaderNames { get; set; } = [];
}
