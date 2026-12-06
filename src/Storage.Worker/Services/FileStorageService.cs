using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using Storage.Worker.Configuration;

namespace Storage.Worker.Services;

/// <summary>
/// Реализация <see cref="IFileStorageService"/>, сохраняющая файлы на локальную файловую систему.
/// </summary>
/// <param name="options">Настройки файлового хранилища (корневой путь).</param>
/// <param name="logger">Логгер.</param>
public partial class FileStorageService(IOptions<StorageSettings> options, ILogger<FileStorageService> logger) : IFileStorageService
{
    /// <summary>
    /// Имя подкаталога для вложений переторжки (согласно ТЗ §3.2.3).
    /// </summary>
    private const string RebookingFolderName = "Переторжка";

    /// <inheritdoc />
    public async Task<string> SaveAttachmentAsync(
        string procurementNumber,
        string contractorName,
        bool isRebooking,
        Stream fileStream,
        string fileName,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(procurementNumber);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentNullException.ThrowIfNull(fileStream);

        if (string.IsNullOrWhiteSpace(options.Value.RootPath))
        {
            throw new InvalidOperationException("Не задан корневой путь хранилища 'Storage:RootPath'.");
        }

        string year = ResolveYear(procurementNumber);
        string safeProcurementNumber = SanitizePathSegment(procurementNumber);
        string safeContractorName = SanitizePathSegment(contractorName);
        string safeFileName = SanitizePathSegment(fileName);

        // Формируем иерархию каталогов: {Год}/{Номер}/{Контрагент}/
        // или {Год}/{Номер}/Переторжка/{Контрагент}/ — согласно ТЗ §3.2.2, §3.2.3 и §7.2.
        // Подкаталог "Переторжка" добавляется только при isRebooking == true,
        // чтобы вложения первичной закупки и переторжки не смешивались (§7.2).
        var segments = new List<string>
        {
            options.Value.RootPath,
            year,
            safeProcurementNumber,
        };

        if (isRebooking)
        {
            segments.Add(RebookingFolderName);
        }

        segments.Add(safeContractorName);

        string directory = Path.Combine([.. segments]);

        // Создаём каталоги, если их ещё нет.
        Directory.CreateDirectory(directory);

        string fullPath = Path.Combine(directory, safeFileName);

        // Сохраняем поток в файл. Файл перезаписывается, чтобы повторная доставка
        // того же сообщения оставалась идемпотентной (не создавала дубликатов).
        await using (FileStream target = new(fullPath, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            await fileStream.CopyToAsync(target, cancellationToken);
        }

        logger.LogInformation(
            "Вложение {FileName} сохранено по пути {FullPath} (Переторжка: {IsRebooking}).",
            safeFileName, fullPath, isRebooking);

        return fullPath;
    }

    /// <summary>
    /// Определяет год закупки. Если в номере закупки присутствует год (например, <c>ЗК-2024-00123</c>),
    /// берётся он; иначе используется текущий год (UTC).
    /// </summary>
    /// <param name="procurementNumber">Номер закупки.</param>
    /// <returns>Год в виде строки из четырёх цифр.</returns>
    private static string ResolveYear(string procurementNumber)
    {
        Match match = YearRegex().Match(procurementNumber);
        return match.Success ? match.Value : DateTime.UtcNow.Year.ToString();
    }

    /// <summary>
    /// Очищает сегмент пути от недопустимых символов, чтобы избежать ошибок при создании каталогов.
    /// </summary>
    /// <param name="segment">Исходный сегмент пути (номер, контрагент или имя файла).</param>
    /// <returns>Безопасный сегмент пути.</returns>
    private static string SanitizePathSegment(string segment)
    {
        if (string.IsNullOrWhiteSpace(segment))
        {
            return "_";
        }

        char[] invalidChars = Path.GetInvalidFileNameChars();
        string cleaned = string.Concat(segment.Select(c => invalidChars.Contains(c) ? '_' : c)).Trim();

        return string.IsNullOrEmpty(cleaned) ? "_" : cleaned;
    }

    /// <summary>
    /// Регулярное выражение для извлечения года (19xx/20xx) из номера закупки.
    /// </summary>
    [GeneratedRegex(@"\b(?:19|20)\d{2}\b")]
    private static partial Regex YearRegex();
}
