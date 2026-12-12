namespace Procurement.Shared.Messages;

/// <summary>
/// Команда ручного запуска ежедневного дайджеста (ТЗ §10).
/// Публикуется <c>Procurement.Api</c> (<c>POST /api/digest/trigger</c>) и обрабатывается
/// <c>Reporting.Worker</c>, который вызывает сервис формирования дайджеста.
/// </summary>
public record DigestTriggerRequested
{
    /// <summary>
    /// Время запроса (в UTC). Устанавливается публикатором в момент публикации.
    /// </summary>
    public DateTime RequestedAt { get; init; }

    /// <summary>
    /// Идентификатор корреляции для сквозной трассировки (ТЗ §4.4).
    /// </summary>
    public string CorrelationId { get; init; } = string.Empty;

    /// <summary>
    /// Кто инициировал запуск (опционально): например, <c>api</c> или логин оператора.
    /// </summary>
    public string? RequestedBy { get; init; }

    /// <summary>
    /// Запрошенная дата дайджеста. Если не указана, формируется дайджест за текущий день.
    /// </summary>
    public DateOnly? Date { get; init; }
}
