namespace Procurement.Shared.Models;

/// <summary>
/// Вложение входящего письма (файл, приложенный к письму).
/// Используется в событии <c>EmailReceived</c> для передачи содержимого файлов между сервисами.
/// </summary>
public class EmailAttachment
{
    /// <summary>
    /// Имя файла вложения (без пути), например <c>proposal.pdf</c>.
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// MIME-тип содержимого (например, <c>application/pdf</c> или <c>text/plain</c>).
    /// </summary>
    public string ContentType { get; set; } = "application/octet-stream";

    /// <summary>
    /// Размер содержимого в байтах.
    /// </summary>
    public long SizeBytes { get; set; }

    /// <summary>
    /// Содержимое файла в виде массива байтов.
    /// При JSON-сериализации (System.Text.Json) массив байтов кодируется строкой в формате base64.
    /// </summary>
    public byte[] Content { get; set; } = [];
}
