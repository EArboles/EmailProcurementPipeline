namespace Procurement.Shared.Messages;

/// <summary>
/// Событие, публикуемое после успешного получения письма из почтового источника.
/// </summary>
public record EmailReceived
{
    /// <summary>
    /// Уникальный идентификатор письма (используется для идемпотентности).
    /// </summary>
    public Guid MessageId { get; init; }

    /// <summary>
    /// Адрес отправителя.
    /// </summary>
    public string From { get; init; } = string.Empty;

    /// <summary>
    /// Тема письма.
    /// </summary>
    public string Subject { get; init; } = string.Empty;

    /// <summary>
    /// Дата и время получения письма (в UTC).
    /// </summary>
    public DateTime ReceivedAt { get; init; }
}