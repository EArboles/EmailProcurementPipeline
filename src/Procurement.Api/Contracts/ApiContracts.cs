namespace Procurement.Api.Contracts;

/// <summary>
/// Элемент списка закупок (<c>GET /api/procurements</c>).
/// </summary>
public sealed record ProcurementListItemDto
{
    /// <summary>Идентификатор закупки.</summary>
    public Guid Id { get; init; }

    /// <summary>Номер закупки (уникальный бизнес-ключ, ТЗ §7.1).</summary>
    public string Number { get; init; } = string.Empty;

    /// <summary>Тип закупки: <c>Primary</c> или <c>Rebooking</c>.</summary>
    public string Type { get; init; } = string.Empty;

    /// <summary>ФИО ответственного.</summary>
    public string? Responsible { get; init; }

    /// <summary>Срок окончания подачи заявок.</summary>
    public DateOnly? Deadline { get; init; }

    /// <summary>Состояние закупки: <c>Open</c>, <c>Closed</c> или <c>Reported</c>.</summary>
    public string State { get; init; } = string.Empty;

    /// <summary>Дата создания записи (UTC).</summary>
    public DateTime CreatedAt { get; init; }

    /// <summary>Дата последнего обновления записи (UTC).</summary>
    public DateTime UpdatedAt { get; init; }
}

/// <summary>
/// Детали закупки (<c>GET /api/procurements/{number}</c>).
/// </summary>
public sealed record ProcurementDetailsDto
{
    /// <summary>Идентификатор закупки.</summary>
    public Guid Id { get; init; }

    /// <summary>Номер закупки.</summary>
    public string Number { get; init; } = string.Empty;

    /// <summary>Тип закупки.</summary>
    public string Type { get; init; } = string.Empty;

    /// <summary>ФИО ответственного.</summary>
    public string? Responsible { get; init; }

    /// <summary>Срок окончания подачи заявок.</summary>
    public DateOnly? Deadline { get; init; }

    /// <summary>Состояние закупки.</summary>
    public string State { get; init; } = string.Empty;

    /// <summary>Дата создания записи (UTC).</summary>
    public DateTime CreatedAt { get; init; }

    /// <summary>Дата последнего обновления записи (UTC).</summary>
    public DateTime UpdatedAt { get; init; }

    /// <summary>Уникальные контрагенты, подавшие предложения.</summary>
    public List<ContractorDto> Contractors { get; init; } = [];

    /// <summary>Общее количество вложений закупки (включая документацию объявления).</summary>
    public int AttachmentCount { get; init; }
}

/// <summary>
/// Контрагент, подавший предложение по закупке.
/// </summary>
public sealed record ContractorDto
{
    /// <summary>Имя контрагента.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>Дата первого сохранённого файла предложения (UTC).</summary>
    public DateTime FirstSubmittedAt { get; init; }
}

/// <summary>
/// Элемент списка отчётов (<c>GET /api/reports</c>).
/// </summary>
public sealed record ReportDto
{
    /// <summary>Идентификатор записи об отчёте.</summary>
    public Guid Id { get; init; }

    /// <summary>Номер закупки, по которой сформирован отчёт.</summary>
    public string ProcurementNumber { get; init; } = string.Empty;

    /// <summary>Полный путь к PDF-отчёту.</summary>
    public string ReportPath { get; init; } = string.Empty;

    /// <summary>Дата и время генерации отчёта (UTC).</summary>
    public DateTime GeneratedAt { get; init; }
}

/// <summary>
/// Ответ на запрос ручного запуска дайджеста (<c>POST /api/digest/trigger</c>).
/// </summary>
public sealed record DigestTriggerResponse
{
    /// <summary>Идентификатор корреляции опубликованной команды.</summary>
    public string CorrelationId { get; init; } = string.Empty;

    /// <summary>Время запроса (UTC).</summary>
    public DateTime RequestedAt { get; init; }

    /// <summary>Запрошенная дата дайджеста (если указана в теле запроса).</summary>
    public DateOnly? Date { get; init; }
}

/// <summary>
/// Тело запроса ручного запуска дайджеста (<c>POST /api/digest/trigger</c>).
/// </summary>
public sealed record DigestTriggerRequest
{
    /// <summary>
    /// Дата дайджеста. Если не указана, Reporting.Worker формирует дайджест за текущий день.
    /// </summary>
    public DateOnly? Date { get; init; }
}

/// <summary>
/// Вложение закупки (<c>GET /api/procurements/{number}/attachments</c>).
/// </summary>
public sealed record AttachmentDto
{
    /// <summary>Идентификатор записи вложения.</summary>
    public Guid Id { get; init; }

    /// <summary>Идентификатор письма, к которому относится вложение.</summary>
    public Guid MessageId { get; init; }

    /// <summary>Домен контрагента; для документации объявления — <c>null</c>.</summary>
    public string? Contractor { get; init; }

    /// <summary>Имя сохранённого файла.</summary>
    public string FileName { get; init; } = string.Empty;

    /// <summary>Путь к файлу в файловом хранилище.</summary>
    public string StoragePath { get; init; } = string.Empty;

    /// <summary>Дата и время сохранения файла (UTC).</summary>
    public DateTime SavedAt { get; init; }
}

/// <summary>
/// Контрагент с количеством закупок (<c>GET /api/contractors</c>).
/// </summary>
public sealed record ContractorSummaryDto
{
    /// <summary>Домен контрагента (часть адреса отправителя после «@»).</summary>
    public string Domain { get; init; } = string.Empty;

    /// <summary>Количество закупок, по которым контрагент подавал предложения.</summary>
    public int ProcurementCount { get; init; }
}

/// <summary>
/// Сообщение из Dead Letter Queue (<c>GET /api/dlq</c>).
/// </summary>
public sealed record DlqMessageDto
{
    /// <summary>Идентификатор сообщения (поле <c>messageId</c> конверта MassTransit).</summary>
    public string MessageId { get; init; } = string.Empty;

    /// <summary>Имя DLQ-очереди, в которой находится сообщение.</summary>
    public string QueueName { get; init; } = string.Empty;

    /// <summary>Тип сообщения (URN из конверта MassTransit).</summary>
    public string? MessageType { get; init; }

    /// <summary>Причина попадания сообщения в DLQ (если сохранена в заголовках).</summary>
    public string? Reason { get; init; }

    /// <summary>Время отправки сообщения (UTC).</summary>
    public DateTime? SentTime { get; init; }

    /// <summary>Количество доставок сообщения (если доступно).</summary>
    public int? DeliveryCount { get; init; }

    /// <summary>Исходный JSON-конверт сообщения.</summary>
    public string Payload { get; init; } = string.Empty;
}

/// <summary>
/// Результат возврата сообщения из DLQ в обработку
/// (<c>POST /api/dlq/{messageId}/requeue</c>).
/// </summary>
public sealed record DlqRequeueResponse
{
    /// <summary>Идентификатор возвращённого сообщения.</summary>
    public string MessageId { get; init; } = string.Empty;

    /// <summary>DLQ-очередь, из которой сообщение было извлечено.</summary>
    public string SourceQueue { get; init; } = string.Empty;

    /// <summary>Exchange, в который сообщение опубликовано для повторной обработки.</summary>
    public string TargetExchange { get; init; } = string.Empty;

    /// <summary>Время возврата сообщения (UTC).</summary>
    public DateTime RequeuedAt { get; init; }
}
