using System.ComponentModel.DataAnnotations;

namespace Procurement.Api.Contracts;

/// <summary>
/// Тело запроса приёма JSON-письма (<c>POST /api/emails</c>).
/// Письмо не сохраняется в БД напрямую: API публикует событие <c>EmailReceived</c>,
/// которое обрабатывает <c>Storage.Worker</c> (ТЗ §5.1).
/// </summary>
public sealed record EmailIngressRequest
{
    /// <summary>
    /// Идентификатор письма. Если не указан, API генерирует новый GUID.
    /// Используется для идемпотентности при повторной доставке (ТЗ §4.1, §7.4).
    /// </summary>
    public Guid? MessageId { get; init; }

    /// <summary>Адрес отправителя.</summary>
    [Required(AllowEmptyStrings = false)]
    public string From { get; init; } = string.Empty;

    /// <summary>Основные получатели письма.</summary>
    public List<string> To { get; init; } = [];

    /// <summary>Получатели в копии.</summary>
    public List<string> Cc { get; init; } = [];

    /// <summary>Получатели в скрытой копии.</summary>
    public List<string> Bcc { get; init; } = [];

    /// <summary>Тема письма.</summary>
    [Required(AllowEmptyStrings = false)]
    public string Subject { get; init; } = string.Empty;

    /// <summary>Текстовое содержимое (тело) письма.</summary>
    public string Body { get; init; } = string.Empty;

    /// <summary>
    /// Дата и время получения письма (UTC). Если не указана, используется текущее время сервера.
    /// </summary>
    public DateTime? ReceivedAt { get; init; }

    /// <summary>Заголовки письма (например, <c>Auto-Submitted</c>).</summary>
    public Dictionary<string, string>? Headers { get; init; }

    /// <summary>Вложения письма.</summary>
    public List<EmailAttachmentRequest>? Attachments { get; init; }
}

/// <summary>
/// Вложение в теле запроса приёма письма (<c>POST /api/emails</c>).
/// Содержимое передаётся в JSON строкой в формате base64 (стандартная сериализация массива байтов).
/// </summary>
public sealed record EmailAttachmentRequest
{
    /// <summary>Имя файла вложения (без пути).</summary>
    [Required(AllowEmptyStrings = false)]
    public string Name { get; init; } = string.Empty;

    /// <summary>MIME-тип содержимого.</summary>
    public string ContentType { get; init; } = "application/octet-stream";

    /// <summary>Содержимое файла (в JSON — base64-строка).</summary>
    public byte[] Content { get; init; } = [];
}

/// <summary>
/// Ответ на приём письма (<c>POST /api/emails</c>).
/// </summary>
public sealed record EmailIngressResponse
{
    /// <summary>Идентификатор принятого письма.</summary>
    public Guid MessageId { get; init; }

    /// <summary>Идентификатор корреляции опубликованного события.</summary>
    public string CorrelationId { get; init; } = string.Empty;

    /// <summary>Дата и время получения письма (UTC).</summary>
    public DateTime ReceivedAt { get; init; }
}

/// <summary>
/// Элемент списка писем (<c>GET /api/emails</c>).
/// </summary>
public sealed record EmailListItemDto
{
    /// <summary>Идентификатор письма.</summary>
    public Guid MessageId { get; init; }

    /// <summary>Адрес отправителя.</summary>
    public string From { get; init; } = string.Empty;

    /// <summary>Тема письма.</summary>
    public string Subject { get; init; } = string.Empty;

    /// <summary>Статус обработки: <c>Received</c>, <c>Processed</c>, <c>Failed</c> или <c>Ignored</c>.</summary>
    public string Status { get; init; } = string.Empty;

    /// <summary>Классификация письма (ТЗ §8).</summary>
    public string Classification { get; init; } = string.Empty;

    /// <summary>Дата и время получения письма (UTC).</summary>
    public DateTime ReceivedAt { get; init; }

    /// <summary>Дата и время обработки письма (UTC).</summary>
    public DateTime ProcessedAt { get; init; }
}
