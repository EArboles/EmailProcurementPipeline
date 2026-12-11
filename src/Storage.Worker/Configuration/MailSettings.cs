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

    /// <summary>
    /// Имя папки для успешно обработанных писем с домашнего домена (ТЗ §3.3.4).
    /// Задаётся только в конфигурации (<c>Mail:ProcessedHomeDomainFolder</c>);
    /// отсутствие значения считается ошибкой конфигурации.
    /// </summary>
    public required string ProcessedHomeDomainFolder { get; set; }

    /// <summary>
    /// Имя папки для успешно обработанных писем контрагентов (ТЗ §3.3.4).
    /// Задаётся только в конфигурации (<c>Mail:ProcessedContractorsFolder</c>);
    /// отсутствие значения считается ошибкой конфигурации.
    /// </summary>
    public required string ProcessedContractorsFolder { get; set; }

    /// <summary>
    /// Имя папки для писем, не отнесённых к объявлению или отклику — например, писем без вложений
    /// либо объявлений без номера закупки (ТЗ §3.2.4, §7.3).
    /// Задаётся только в конфигурации (<c>Mail:OtherFolder</c>);
    /// отсутствие значения считается ошибкой конфигурации.
    /// </summary>
    public required string OtherFolder { get; set; }

    /// <summary>
    /// Имя папки для ошибочных писем с домашнего домена (ТЗ §3.3.4).
    /// Задаётся только в конфигурации (<c>Mail:ErrorsHomeDomainFolder</c>);
    /// отсутствие значения считается ошибкой конфигурации.
    /// </summary>
    public required string ErrorsHomeDomainFolder { get; set; }

    /// <summary>
    /// Имя папки для ошибочных писем контрагентов (ТЗ §3.3.4).
    /// Задаётся только в конфигурации (<c>Mail:ErrorsContractorsFolder</c>);
    /// отсутствие значения считается ошибкой конфигурации.
    /// </summary>
    public required string ErrorsContractorsFolder { get; set; }
}
