using System.ComponentModel.DataAnnotations;

namespace Storage.Worker.Data.Entities;

/// <summary>
/// Сущность для хранения метаданных входящего письма.
/// </summary>
public class EmailEntity
{
    /// <summary>
    /// Идентификатор письма (используется для идемпотентности).
    /// </summary>
    [Key]
    public Guid MessageId { get; set; }

    /// <summary>
    /// Адрес отправителя.
    /// </summary>
    [Required]
    public string FromAddress { get; set; } = string.Empty;

    /// <summary>
    /// Тема письма.
    /// </summary>
    [Required]
    public string Subject { get; set; } = string.Empty;

    /// <summary>
    /// Статус обработки (Processed, Failed и т.д.).
    /// </summary>
    public string Status { get; set; } = "Processed";

    /// <summary>
    /// Дата получения.
    /// </summary>
    public DateTime ReceivedAt { get; set; }

    /// <summary>
    /// Дата обработки.
    /// </summary>
    public DateTime ProcessedAt { get; set; } = DateTime.UtcNow;
}