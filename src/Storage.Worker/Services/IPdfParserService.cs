using Storage.Worker.Models;

namespace Storage.Worker.Services;

/// <summary>
/// Сервис извлечения данных о закупке из PDF-документации (согласно ТЗ §3.2.1).
/// Парсинг выполняется по конфигурируемым шаблонам регулярных выражений (ТЗ §6, секция "PdfParsing").
/// </summary>
public interface IPdfParserService
{
    /// <summary>
    /// Извлекает данные о закупке из PDF-документа.
    /// </summary>
    /// <param name="pdfContent">Содержимое PDF-файла.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>
    /// Результат с явным статусом: <see cref="ParseStatus.Success"/> с данными закупки,
    /// <see cref="ParseStatus.NoDataFound"/> — если не найдены номер и/или ответственный,
    /// <see cref="ParseStatus.InvalidDocument"/> — если PDF повреждён или не содержит текста.
    /// </returns>
    Task<ParseResult> ParseAsync(byte[] pdfContent, CancellationToken cancellationToken = default);
}
