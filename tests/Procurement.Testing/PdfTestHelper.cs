using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

using UglyToad.PdfPig;

namespace Procurement.Testing;

/// <summary>
/// Общий хелпер для работы с PDF в тестах: генерация тестовых документов (QuestPDF)
/// и чтение текста готовых PDF (PdfPig). Используется всеми тестовыми проектами,
/// чтобы не дублировать код создания и разбора документов.
/// </summary>
public static class PdfTestHelper
{
    /// <summary>
    /// Настраивает QuestPDF (лицензия Community и системные шрифты) один раз для всего процесса тестов.
    /// Метод идемпотентен: повторные вызовы безопасны.
    /// </summary>
    static PdfTestHelper() => EnsureConfigured();

    /// <summary>
    /// Гарантирует, что QuestPDF настроен до первой генерации документа
    /// (обязательно вызывать из статического конструктора тестового класса,
    /// если PDF генерируется внутри тестируемого кода).
    /// </summary>
    public static void EnsureConfigured()
    {
        // В QuestPDF 2026.9+ системные шрифты отключены по умолчанию.
        // Включаем их обратно (или используем встроенный Lato, который поддерживает кириллицу).
        QuestPDF.Settings.License = LicenseType.Community;
        QuestPDF.Settings.UseSystemFonts = false;
        // Встроенный Lato от QuestPDF поддерживает кириллицу и работает на Linux.
    }

    /// <summary>
    /// Генерирует PDF-документ в памяти: каждая переданная строка выводится отдельной строкой.
    /// </summary>
    /// <param name="lines">Строки текста документа.</param>
    /// <returns>Содержимое PDF-файла.</returns>
    public static byte[] CreatePdf(params string[] lines) =>
        Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(40);

                page.Content().Column(column =>
                {
                    foreach (string line in lines)
                    {
                        column.Item().Text(line);
                    }
                });
            });
        }).GeneratePdf();

    /// <summary>
    /// Генерирует PDF-документ и сохраняет его в указанный каталог.
    /// </summary>
    /// <param name="directory">Каталог сохранения (создаётся при необходимости).</param>
    /// <param name="fileName">Имя файла.</param>
    /// <param name="lines">Строки текста документа.</param>
    /// <returns>Полный путь к созданному PDF-файлу.</returns>
    public static string CreatePdfFile(string directory, string fileName, params string[] lines)
    {
        Directory.CreateDirectory(directory);

        string path = Path.Combine(directory, fileName);
        File.WriteAllBytes(path, CreatePdf(lines));

        return path;
    }

    /// <summary>
    /// Извлекает весь текст из PDF-документа (страницы объединяются через перевод строки).
    /// </summary>
    /// <param name="content">Содержимое PDF-файла.</param>
    /// <returns>Извлечённый текст документа.</returns>
    public static string ReadText(byte[] content)
    {
        using PdfDocument document = PdfDocument.Open(content);

        return string.Join(
            Environment.NewLine,
            document.GetPages().Select(page => page.Text));
    }

    /// <summary>
    /// Извлекает весь текст из PDF-файла по указанному пути.
    /// </summary>
    /// <param name="path">Путь к PDF-файлу.</param>
    /// <returns>Извлечённый текст документа.</returns>
    public static string ReadText(string path) => ReadText(File.ReadAllBytes(path));
}
