namespace Storage.Worker.Models;

/// <summary>
/// Тип закупки (согласно ТЗ §3.2.1 и §7.1).
/// </summary>
public enum ProcurementType
{
    /// <summary>
    /// Первичное объявление закупки.
    /// </summary>
    Primary = 0,

    /// <summary>
    /// Переторжка — новое состояние той же закупки (номер не меняется, ТЗ §7.1).
    /// </summary>
    Rebooking = 1
}

/// <summary>
/// Данные о закупке, извлечённые из PDF-документации (согласно ТЗ §3.2.1).
/// </summary>
public sealed record ProcurementData
{
    /// <summary>
    /// Номер закупки (бизнес-ключ: один номер — одна закупка, ТЗ §7.1).
    /// </summary>
    public required string Number { get; init; }

    /// <summary>
    /// ФИО ответственного за закупку.
    /// </summary>
    public required string Responsible { get; init; }

    /// <summary>
    /// Срок окончания подачи заявок — только дата, без времени.
    /// <c>null</c>, если дата не найдена или не распознана.
    /// </summary>
    public DateOnly? Deadline { get; init; }

    /// <summary>
    /// Тип закупки: первичная (<see cref="ProcurementType.Primary"/>) или переторжка (<see cref="ProcurementType.Rebooking"/>).
    /// </summary>
    public ProcurementType Type { get; init; } = ProcurementType.Primary;
}
