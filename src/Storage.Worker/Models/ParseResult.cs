namespace Storage.Worker.Models;

/// <summary>
/// Результат извлечения данных о закупке из PDF-документа.
/// Явно передаёт причину неудачи вместо возврата <c>null</c> (ТЗ §3.2.1, §4.2).
/// </summary>
public sealed record ParseResult
{
    /// <summary>
    /// Статус извлечения.
    /// </summary>
    public ParseStatus Status { get; init; }

    /// <summary>
    /// Извлечённые данные закупки. Заполнено только при <see cref="ParseStatus.Success"/>.
    /// </summary>
    public ProcurementData? Data { get; init; }

    /// <summary>
    /// Причина неудачи (для логов и DLQ). Заполнено при статусах, отличных от <see cref="ParseStatus.Success"/>.
    /// </summary>
    public string? ErrorMessage { get; init; }

    /// <summary>
    /// Признак успешного извлечения данных.
    /// </summary>
    public bool IsSuccess => Status == ParseStatus.Success;

    /// <summary>
    /// Создаёт успешный результат с извлечёнными данными.
    /// </summary>
    /// <param name="data">Данные закупки.</param>
    /// <returns>Результат со статусом <see cref="ParseStatus.Success"/>.</returns>
    public static ParseResult Success(ProcurementData data) => new()
    {
        Status = ParseStatus.Success,
        Data = data
    };

    /// <summary>
    /// Создаёт результат «данные не найдены» (номер и/или ответственный отсутствуют).
    /// </summary>
    /// <param name="errorMessage">Причина, по которой данные не найдены.</param>
    /// <returns>Результат со статусом <see cref="ParseStatus.NoDataFound"/>.</returns>
    public static ParseResult NoDataFound(string errorMessage) => new()
    {
        Status = ParseStatus.NoDataFound,
        ErrorMessage = errorMessage
    };

    /// <summary>
    /// Создаёт результат «документ недействителен» (PDF повреждён или не содержит текста).
    /// </summary>
    /// <param name="errorMessage">Причина, по которой документ не может быть прочитан.</param>
    /// <returns>Результат со статусом <see cref="ParseStatus.InvalidDocument"/>.</returns>
    public static ParseResult InvalidDocument(string errorMessage) => new()
    {
        Status = ParseStatus.InvalidDocument,
        ErrorMessage = errorMessage
    };
}
