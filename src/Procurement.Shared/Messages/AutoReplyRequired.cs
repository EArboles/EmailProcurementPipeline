namespace Procurement.Shared.Messages;

/// <summary>
/// Событие, публикуемое <c>Storage.Worker</c>, когда письмо-отклик контрагента не может быть обработано
/// и отправителю требуется автоматический ответ (ТЗ §3.2.2).
/// Событие не содержит текста ответа: формирование и отправка письма — ответственность подписчика.
/// </summary>
public record AutoReplyRequired
{
    /// <summary>
    /// Идентификатор исходного письма, на которое требуется ответить (используется для корреляции и идемпотентности).
    /// </summary>
    public Guid MessageId { get; init; }

    /// <summary>
    /// Адрес получателя автоответа (обычно адрес отправителя исходного письма).
    /// </summary>
    public string RecipientEmail { get; init; } = string.Empty;

    /// <summary>
    /// Причина автоответа: <c>Закупка не найдена</c> или <c>Срок истек</c>.
    /// </summary>
    public string Reason { get; init; } = string.Empty;
}
