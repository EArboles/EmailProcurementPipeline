using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

using Storage.Worker.Configuration;

namespace Storage.Worker.Services;

/// <summary>
/// Реализация <see cref="IFileStorageService"/>, сохраняющая файлы на локальную файловую систему.
/// </summary>
/// <param name="options">Настройки файлового хранилища (корневой путь).</param>
/// <param name="logger">Логгер.</param>
/// <param name="timeProvider">
/// Поставщик текущего времени (UTC): используется для года в пути и уникальной метки времени
/// в имени файла. В тестах подменяется <c>FakeTimeProvider</c>.
/// </param>
public partial class FileStorageService(
    IOptions<StorageSettings> options,
    ILogger<FileStorageService> logger,
    TimeProvider timeProvider) : IFileStorageService
{
    /// <summary>
    /// Имя подкаталога для вложений переторжки (согласно ТЗ §3.2.3).
    /// </summary>
    private const string RebookingFolderName = "Переторжка";

    /// <summary>
    /// Явный список недопустимых в именах файлов символов.
    /// Используется вместо <see cref="Path.GetInvalidFileNameChars"/> ради одинакового поведения
    /// на всех операционных системах: набор символов из <see cref="Path.GetInvalidFileNameChars"/>
    /// зависит от платформы (например, на Linux символ ':' считается допустимым).
    /// </summary>
    private static readonly char[] InvalidFileNameChars = ['<', '>', ':', '"', '/', '\\', '|', '?', '*'];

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
            throw new InvalidOperationException("Не задан корневой путь хранилища 'Storage:RootPath'.");

        string year = ResolveYear(procurementNumber);
        string safeProcurementNumber = SanitizePathSegment(procurementNumber);
        string safeFileName = SanitizePathSegment(fileName);

        // Формируем иерархию каталогов согласно ТЗ §3.2.2, §3.2.3 и §7.2:
        //   объявление закупки (contractorName пустой) — {Год}/{Номер}/имя_файла;
        //   отклик контрагента — {Год}/{Номер}/{Контрагент}/имя_файла;
        //   переторжка — {Год}/{Номер}/Переторжка/[{Контрагент}/]имя_файла.
        // Подкаталог "Переторжка" добавляется только при isRebooking == true,
        // чтобы вложения первичной закупки и переторжки не смешивались (§7.2).
        List<string> segments =
        [
            options.Value.RootPath,
            year,
            safeProcurementNumber,
        ];

        if (isRebooking)
            segments.Add(RebookingFolderName);

        // Пустой contractorName означает, что файл сохраняется в корень папки закупки
        // (вложения письма-объявления), поэтому папка контрагента не создаётся.
        if (!string.IsNullOrWhiteSpace(contractorName))
            segments.Add(SanitizePathSegment(contractorName));

        string directory = Path.Combine([.. segments]);

        // Создаём каталоги, если их ещё нет.
        Directory.CreateDirectory(directory);

        string fullPath = Path.Combine(directory, safeFileName);

        if (File.Exists(fullPath))
        {
            // Идемпотентность: если в файле уже лежит ровно то же содержимое
            // (повторная доставка того же письма), файл не перезаписывается и новый не создаётся.
            if (await HasSameContentAsync(fullPath, fileStream, cancellationToken))
            {
                logger.LogInformation(
                    "Вложение {FileName} уже сохранено по пути {FullPath} с тем же содержимым. Повторная запись не требуется.",
                    safeFileName, fullPath);

                return fullPath;
            }

            // Иначе не перезаписываем существующий файл, чтобы не потерять предыдущую версию документа
            // (контрагент мог прислать несколько версий одного файла) — добавляем уникальный суффикс.
            fullPath = ResolveUniquePath(directory, safeFileName);

            logger.LogInformation(
                "Файл {FileName} уже существует в каталоге {Directory}. Вложение сохранено под уникальным именем {UniqueFileName}.",
                safeFileName, directory, Path.GetFileName(fullPath));
        }

        // FileMode.CreateNew гарантирует, что существующий файл не будет перезаписан.
        await using (FileStream target = new(fullPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            await fileStream.CopyToAsync(target, cancellationToken);

        logger.LogInformation(
            "Вложение {FileName} сохранено по пути {FullPath} (Переторжка: {IsRebooking}).",
            safeFileName, fullPath, isRebooking);

        return fullPath;
    }

    /// <summary>
    /// Проверяет, совпадает ли содержимое уже сохранённого файла с содержимым потока.
    /// Сравнение выполняется по SHA-256 хэшам, поэтому файлы не загружаются в память целиком.
    /// Используется для сохранения идемпотентности: повторная доставка того же письма
    /// не должна приводить к созданию копии файла.
    /// </summary>
    /// <param name="path">Путь к существующему файлу.</param>
    /// <param name="incoming">Поток с новым содержимым (должен поддерживать позиционирование).</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns><c>true</c>, если содержимое файлов совпадает.</returns>
    private static async Task<bool> HasSameContentAsync(string path, Stream incoming, CancellationToken cancellationToken)
    {
        if (!incoming.CanSeek)
            // Без возможности перемотать поток сравнить содержимое нельзя — считаем файлы разными.
            return false;

        byte[] existingHash;
        await using (FileStream source = new(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            existingHash = await ComputeHashAsync(source, cancellationToken);

        incoming.Position = 0;
        byte[] incomingHash = await ComputeHashAsync(incoming, cancellationToken);

        // Возвращаем поток в начало, чтобы при несовпадении содержимое можно было записать в новый файл.
        incoming.Position = 0;

        return existingHash.AsSpan().SequenceEqual(incomingHash);
    }

    /// <summary>
    /// Вычисляет SHA-256 хэш потока поблочно, не загружая всё содержимое в память.
    /// Позиция потока после вычисления не восстанавливается — это делает вызывающий код.
    /// </summary>
    /// <param name="stream">Поток с содержимым файла.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Хэш потока в виде массива байтов.</returns>
    private static async Task<byte[]> ComputeHashAsync(Stream stream, CancellationToken cancellationToken)
    {
        using SHA256 sha256 = SHA256.Create();
        return await sha256.ComputeHashAsync(stream, cancellationToken);
    }

    /// <summary>
    /// Подбирает уникальное имя файла в каталоге, не перезаписывая существующие файлы:
    /// <c>proposal.pdf</c> → <c>proposal (1).pdf</c> → <c>proposal (2).pdf</c> и т.д.
    /// Если все индексы заняты, к имени добавляется временная метка.
    /// </summary>
    /// <param name="directory">Каталог, в котором сохраняется файл.</param>
    /// <param name="fileName">Исходное (очищенное) имя файла.</param>
    /// <returns>Полный путь, по которому файл ещё не существует.</returns>
    private string ResolveUniquePath(string directory, string fileName)
    {
        string stem = Path.GetFileNameWithoutExtension(fileName);
        string extension = Path.GetExtension(fileName);

        for (int index = 1; index <= 1000; index++)
        {
            string candidate = Path.Combine(directory, $"{stem} ({index}){extension}");

            if (!File.Exists(candidate))
                return candidate;
        }

        DateTime now = timeProvider.GetUtcNow().UtcDateTime;
        string timestamped = Path.Combine(directory, $"{stem}_{now:yyyyMMdd_HHmmss}{extension}");
        return timestamped;
    }

    /// <summary>
    /// Определяет год закупки. Если в номере закупки присутствует год (например, <c>ЗК-2024-00123</c>),
    /// берётся он; иначе используется текущий год (UTC).
    /// </summary>
    /// <param name="procurementNumber">Номер закупки.</param>
    /// <returns>Год в виде строки из четырёх цифр.</returns>
    private string ResolveYear(string procurementNumber)
    {
        Match match = YearRegex().Match(procurementNumber);
        return match.Success ? match.Value : timeProvider.GetUtcNow().UtcDateTime.Year.ToString();
    }

    /// <summary>
    /// Очищает сегмент пути от недопустимых символов, чтобы избежать ошибок при создании каталогов.
    /// </summary>
    /// <param name="segment">Исходный сегмент пути (номер, контрагент или имя файла).</param>
    /// <returns>Безопасный сегмент пути.</returns>
    private static string SanitizePathSegment(string segment)
    {
        if (string.IsNullOrWhiteSpace(segment))
            return "_";

        string cleaned = string.Concat(segment.Select(c => InvalidFileNameChars.Contains(c) ? '_' : c)).Trim();

        return string.IsNullOrEmpty(cleaned) ? "_" : cleaned;
    }

    /// <summary>
    /// Регулярное выражение для извлечения года (19xx/20xx) из номера закупки.
    /// </summary>
    [GeneratedRegex(@"\b(?:19|20)\d{2}\b")]
    private static partial Regex YearRegex();
}
