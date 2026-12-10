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
}
