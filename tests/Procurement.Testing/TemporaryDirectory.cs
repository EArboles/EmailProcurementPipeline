namespace Procurement.Testing;

/// <summary>
/// Временный каталог, удаляемый после завершения теста.
/// Используется для проверки файловых артефактов (PDF-отчёты, сохранённые вложения).
/// </summary>
public sealed class TemporaryDirectory : IDisposable
{
    /// <summary>
    /// Создаёт уникальный временный каталог.
    /// </summary>
    /// <param name="folderName">Имя подкаталога внутри системного каталога временных файлов.</param>
    public TemporaryDirectory(string folderName = "ProcurementTests")
    {
        Path = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            folderName,
            Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(Path);
    }

    /// <summary>
    /// Полный путь к временному каталогу.
    /// </summary>
    public string Path { get; }

    /// <summary>
    /// Рекурсивно удаляет временный каталог, игнорируя ошибки файловой системы.
    /// </summary>
    public void Dispose()
    {
        if (!Directory.Exists(Path))
            return;

        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
            // Не роняем тест из-за временных блокировок ФС при очистке.
        }
        catch (UnauthorizedAccessException)
        {
            // Не роняем тест из-за прав доступа при очистке.
        }
    }
}
