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
    /// Статус обработки письма (ТЗ §8). По умолчанию — <see cref="EmailStatus.Received"/>.
    /// </summary>
    public EmailStatus Status { get; set; } = EmailStatus.Received;

    /// <summary>
    /// Классификация письма (ТЗ §8). По умолчанию — <see cref="EmailClassification.Unknown"/>.
    /// </summary>
    public EmailClassification Classification { get; set; } = EmailClassification.Unknown;

    /// <summary>
    /// Дата получения.
    /// </summary>
    public DateTime ReceivedAt { get; set; }

    /// <summary>
    /// Дата обработки.
    /// </summary>
    public DateTime ProcessedAt { get; set; } = DateTime.UtcNow;
}