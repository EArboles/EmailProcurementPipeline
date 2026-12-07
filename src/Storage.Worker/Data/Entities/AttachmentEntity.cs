using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Storage.Worker.Data.Entities;

/// <summary>
/// Сущность вложения письма (таблица <c>attachments</c>, ТЗ §8).
/// Хранит метаданные сохранённого на диск файла и связывает его с письмом и закупкой.
/// </summary>
public class AttachmentEntity
{
    /// <summary>
    /// Идентификатор записи вложения.
    /// </summary>
    [Key]
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>
    /// Идентификатор письма, к которому относится вложение (внешний ключ на <see cref="EmailEntity"/>).
    /// </summary>
    [Required]
    public Guid MessageId { get; set; }

    /// <summary>
    /// Идентификатор закупки, к которой относится вложение (внешний ключ на <see cref="ProcurementEntity"/>).
    /// Может быть <c>null</c>, если вложение не удалось привязать к закупке.
    /// </summary>
    public Guid? ProcurementId { get; set; }

    /// <summary>
    /// Имя контрагента-отправителя (домен), используемое как папка. Для объявления закупки — <c>null</c>.
    /// </summary>
    public string? Contractor { get; set; }

    /// <summary>
    /// Имя сохранённого файла (без пути).
    /// </summary>
    [Required]
    public string FileName { get; set; } = string.Empty;

    /// <summary>
    /// Путь к сохранённому файлу в файловом хранилище.
    /// </summary>
    [Required]
    public string StoragePath { get; set; } = string.Empty;

    /// <summary>
    /// Дата и время сохранения вложения (UTC).
    /// </summary>
    public DateTime SavedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Навигационное свойство к письму, которому принадлежит вложение.
    /// </summary>
    [ForeignKey(nameof(MessageId))]
    public EmailEntity? Email { get; set; }
}
