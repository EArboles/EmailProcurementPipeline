namespace Procurement.Shared.Messages;

/// <summary>
/// Событие, публикуемое <c>Reporting.Worker</c> после формирования ежедневного дайджеста (ТЗ §3.3.2, §3.3.3).
/// Служит триггером для рассылки: подписчик (эмулятор почтового сервера) отправляет письмо
/// с PDF-дайджестом во вложении.
/// </summary>
public record DigestReady
{
    /// <summary>
    /// Полный путь к сформированному PDF-дайджесту:
    /// <c>{RootPath}/digests/{yyyy-MM-dd}.pdf</c>.
    /// </summary>
    public string DigestPath { get; init; } = string.Empty;

    /// <summary>
    /// Дата, за которую сформирован дайджест (без времени).
    /// </summary>
    public DateOnly DigestDate { get; init; }

    /// <summary>
    /// Список адресов получателей сводного письма (ТЗ §3.3.3).
    /// </summary>
    public List<string> Recipients { get; init; } = [];

    /// <summary>
    /// Тема письма, например <c>Дайджест закупок за 10.12.2026</c>.
    /// </summary>
    public string Subject { get; init; } = string.Empty;

    /// <summary>
    /// Текст письма, например «Уважаемые коллеги, за 10.12.2026 были завершены 3 торгов...».
    /// </summary>
    public string Body { get; init; } = string.Empty;

    /// <summary>
    /// Время создания события (в UTC).
    /// </summary>
    public DateTime OccurredAt { get; init; }

    /// <summary>
    /// Идентификатор корреляции для сквозной трассировки (ТЗ §4.4).
    /// Формируется как <c>digest-{yyyy-MM-dd}</c>.
    /// </summary>
    public string CorrelationId { get; init; } = string.Empty;
}
