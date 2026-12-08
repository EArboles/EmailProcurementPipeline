namespace Procurement.Shared.Messages;

/// <summary>
/// Событие, публикуемое <c>Storage.Worker</c> после успешного сохранения закупки —
/// объявления либо переторжки (ТЗ §3.2.1, §3.2.3, §5.2).
/// Служит триггером для <c>Reporting.Worker</c>: подписчик формирует итоговый PDF-отчёт
/// и сохраняет его в корень папки закупки (ТЗ §3.3.1).
/// </summary>
public record ProcurementAnnounced
{
    /// <summary>
    /// Номер закупки — уникальный бизнес-ключ (ТЗ §7.1). Используется подписчиком
    /// для поиска папки закупки в файловом хранилище.
    /// </summary>
    public string ProcurementNumber { get; init; } = string.Empty;

    /// <summary>
    /// Срок окончания подачи заявок — только дата, без времени (ТЗ §3.2.1).
    /// Может отсутствовать, если срок не удалось извлечь из документации закупки.
    /// </summary>
    public DateOnly? Deadline { get; init; }

    /// <summary>
    /// Время создания события (в UTC). Устанавливается публикатором в момент публикации (ТЗ §5.2).
    /// </summary>
    public DateTime OccurredAt { get; init; }

    /// <summary>
    /// Идентификатор корреляции для сквозной трассировки закупки по всей системе (ТЗ §4.4, §5.2).
    /// Совпадает с <c>CorrelationId</c> исходного письма-объявления.
    /// </summary>
    public string CorrelationId { get; init; } = string.Empty;
}
