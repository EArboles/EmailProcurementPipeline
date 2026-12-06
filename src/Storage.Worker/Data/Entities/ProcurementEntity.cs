using System.ComponentModel.DataAnnotations;

namespace Storage.Worker.Data.Entities;

/// <summary>
/// Сущность закупки (таблица <c>procurements</c>, ТЗ §8).
/// Номер закупки — уникальный бизнес-ключ: один номер — одна запись (ТЗ §7.1).
/// При переторжке существующая запись обновляется, а не создаётся заново.
/// </summary>
public class ProcurementEntity
{
    /// <summary>
    /// Идентификатор записи.
    /// </summary>
    [Key]
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>
    /// Номер закупки (бизнес-ключ, уникален, ТЗ §7.1).
    /// </summary>
    [Required]
    public string Number { get; set; } = string.Empty;

    /// <summary>
    /// Тип закупки: <c>Primary</c> (первичное объявление) или <c>Rebooking</c> (переторжка, ТЗ §3.2.1, §7.1).
    /// </summary>
    [Required]
    public string Type { get; set; } = string.Empty;

    /// <summary>
    /// ФИО ответственного за закупку (извлекается из PDF, ТЗ §3.2.1).
    /// </summary>
    public string? Responsible { get; set; }

    /// <summary>
    /// Срок окончания подачи заявок — только дата, без времени (ТЗ §8).
    /// </summary>
    public DateOnly? Deadline { get; set; }

    /// <summary>
    /// Состояние закупки: <c>Open</c>, <c>Closed</c> или <c>Reported</c> (ТЗ §8).
    /// </summary>
    [Required]
    public string State { get; set; } = "Open";

    /// <summary>
    /// Дата и время создания записи (UTC).
    /// </summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Дата и время последнего обновления записи (UTC).
    /// Обновляется при переторжке и смене состояния (ТЗ §7.1, §8).
    /// </summary>
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
