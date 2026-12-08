using System.ComponentModel.DataAnnotations;

namespace Reporting.Worker.Data.Entities;

/// <summary>
/// Сущность сформированного отчёта (таблица <c>reports</c>, ТЗ §8).
/// Хранит сведения о сгенерированном PDF-отчёте по закупке.
/// </summary>
public class ReportEntity
{
    /// <summary>
    /// Идентификатор записи.
    /// </summary>
    [Key]
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>
    /// Номер закупки, по которой сформирован отчёт (бизнес-ключ, ТЗ §7.1).
    /// </summary>
    [Required]
    public string ProcurementNumber { get; set; } = string.Empty;

    /// <summary>
    /// Полный путь к сгенерированному PDF-отчёту на файловой системе.
    /// </summary>
    [Required]
    public string ReportPath { get; set; } = string.Empty;

    /// <summary>
    /// Дата и время генерации отчёта (UTC).
    /// </summary>
    public DateTime GeneratedAt { get; set; } = DateTime.UtcNow;
}
