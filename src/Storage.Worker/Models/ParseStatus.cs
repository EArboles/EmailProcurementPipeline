namespace Storage.Worker.Models;

/// <summary>
/// Статус извлечения данных о закупке из PDF-документа.
/// </summary>
public enum ParseStatus
{
    /// <summary>
    /// Данные успешно извлечены.
    /// </summary>
    Success = 0,

    /// <summary>
    /// Документ прочитан, но обязательные поля (номер и/или ответственный) не найдены.
    /// </summary>
    NoDataFound = 1,

    /// <summary>
    /// Документ не удалось прочитать: файл повреждён или не содержит текстового слоя.
    /// </summary>
    InvalidDocument = 2
}
