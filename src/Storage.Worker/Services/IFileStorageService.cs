namespace Storage.Worker.Services;

/// <summary>
/// Сервис сохранения файлов (вложений писем) в файловое хранилище.
/// Формирует иерархию каталогов согласно ТЗ (§3.2.2 и §3.2.3, §7.2).
/// </summary>
public interface IFileStorageService
{
    /// <summary>
    /// Сохраняет поток файла (вложение) в файловое хранилище.
    /// </summary>
    /// <param name="procurementNumber">Номер закупки (например, <c>ЗК-2024-00123</c>).</param>
    /// <param name="contractorName">Имя контрагента-отправителя.</param>
    /// <param name="isRebooking">
    /// Признак переторжки. Если <c>true</c>, файл сохраняется в подкаталог <c>Переторжка</c>,
    /// чтобы вложения первичной закупки и переторжки не смешивались (§7.2).
    /// </param>
    /// <param name="fileStream">Поток с содержимым файла.</param>
    /// <param name="fileName">Имя файла (без пути).</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Абсолютный путь к сохранённому файлу (для записи в БД).</returns>
    Task<string> SaveAttachmentAsync(
        string procurementNumber,
        string contractorName,
        bool isRebooking,
        Stream fileStream,
        string fileName,
        CancellationToken cancellationToken = default);
}
