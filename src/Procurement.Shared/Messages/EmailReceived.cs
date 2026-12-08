using Procurement.Shared.Models;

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
    /// Время создания события (в UTC). Устанавливается публикатором в момент публикации
    /// и используется для расчёта задержек обработки и хронологического анализа (ТЗ §5.2).
    /// </summary>
    public DateTime OccurredAt { get; init; }

    /// <summary>
    /// Идентификатор корреляции для сквозной трассировки письма по всей системе (ТЗ §4.4).
    /// По умолчанию (если значение не задано) совпадает с <see cref="MessageId"/>,
    /// что позволяет отследить путь одного письма в логах всех сервисов.
    /// </summary>
    public string CorrelationId
    {
        get => _correlationId ?? MessageId.ToString();
        init => _correlationId = value;
    }

    /// <summary>
    /// Явно заданный идентификатор корреляции. Если он не заполнен, используется <see cref="MessageId"/>.
    /// </summary>
    private readonly string? _correlationId;

    /// <summary>
    /// Адрес отправителя.
    /// </summary>
    public string From { get; init; } = string.Empty;

    /// <summary>
    /// Основные получатели письма (заголовок <c>To</c>).
    /// </summary>
    public List<string> To { get; init; } = [];

    /// <summary>
    /// Получатели в копии (заголовок <c>Cc</c>) — обычно ящик нашего обработчика.
    /// </summary>
    public List<string> Cc { get; init; } = [];

    /// <summary>
    /// Получатели в скрытой копии (заголовок <c>Bcc</c>) — часто используется для рассылки контрагентам.
    /// </summary>
    public List<string> Bcc { get; init; } = [];

    /// <summary>
    /// Тема письма.
    /// </summary>
    public string Subject { get; init; } = string.Empty;

    /// <summary>
    /// Текстовое содержимое (тело) письма.
    /// </summary>
    public string Body { get; init; } = string.Empty;

    /// <summary>
    /// Дата и время получения письма (в UTC).
    /// </summary>
    public DateTime ReceivedAt { get; init; }

    /// <summary>
    /// Заголовки письма (включая, например, <c>Auto-Submitted</c>).
    /// Используются для распознавания автоответов и служебных сообщений (ТЗ §3.1.3).
    /// </summary>
    public Dictionary<string, string> Headers { get; init; } = [];

    /// <summary>
    /// Список вложений письма. Письмо без вложений содержит пустой список (согласно ТЗ §7.3).
    /// </summary>
    public List<EmailAttachment> Attachments { get; init; } = [];
}
