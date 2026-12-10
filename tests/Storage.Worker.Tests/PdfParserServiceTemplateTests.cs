using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Procurement.Testing;
using Storage.Worker.Configuration;
using Storage.Worker.Models;
using Storage.Worker.Services;

namespace Storage.Worker.Tests;

/// <summary>
/// Юнит-тесты для <see cref="PdfParserService"/>, проверяющие работу нескольких шаблонов
/// регулярных выражений и защиту от «катастрофического» бэктрекинга (ТЗ §6).
/// PDF-документы генерируются общим хелпером <see cref="PdfTestHelper"/>.
/// </summary>
public sealed class PdfParserServiceTemplateTests
{
    /// <summary>
    /// Настраивает QuestPDF до генерации PDF внутри задачи.
    /// </summary>
    static PdfParserServiceTemplateTests() => PdfTestHelper.EnsureConfigured();

    /// <summary>
    /// Регулярное выражение номера закупки из первого шаблона.
    /// </summary>
    private const string FirstNumberPattern = "№\\s*закупки[:\\s]*(?<value>[\\w-]+)";

    /// <summary>
    /// Регулярное выражение ФИО ответственного из первого шаблона.
    /// </summary>
    private const string FirstResponsiblePattern =
        "Ответственн\\w+[:\\s]*(?<value>[А-ЯЁ][а-яё]+\\s+[А-ЯЁ]\\.\\s*[А-ЯЁ]\\.)";

    /// <summary>
    /// Регулярное выражение номера закупки из второго шаблона.
    /// Разделитель между словами задан как <c>\s+</c>: PdfPig может разбить слова строки
    /// на разные строки текста из-за разницы Y-координат, и литеральный пробел тогда не совпадёт.
    /// </summary>
    private const string SecondNumberPattern = "Внутренний\\s+номер[:\\s]*(?<value>[\\w-]+)";

    /// <summary>
    /// Регулярное выражение ФИО ответственного из второго шаблона.
    /// </summary>
    private const string SecondResponsiblePattern =
        "Куратор[:\\s]*(?<value>[А-ЯЁ][а-яё]+\\s+[А-ЯЁ]\\.\\s*[А-ЯЁ]\\.)";

    /// <summary>
    /// Номер из первого шаблона.
    /// </summary>
    private const string FirstNumber = "ЗК-2024-00123";

    /// <summary>
    /// Номер из второго шаблона.
    /// </summary>
    private const string SecondNumber = "ЗК-2024-99999";

    /// <summary>
    /// Создаёт сервис парсинга со стратегией <c>Ignore</c> (отсутствие данных возвращается как <c>NoDataFound</c>).
    /// </summary>
    /// <param name="templates">Шаблоны извлечения данных (применяются по порядку).</param>
    /// <returns>Экземпляр <see cref="PdfParserService"/>.</returns>
    private static PdfParserService CreateService(params PdfParsingTemplate[] templates) =>
        CreateService("Ignore", templates);

    /// <summary>
    /// Создаёт сервис парсинга с заданным набором шаблонов и стратегией при отсутствии совпадений.
    /// </summary>
    /// <param name="fallbackOnNoMatch">
    /// Стратегия при отсутствии совпадений по шаблонам: <c>Ignore</c> — вернуть <c>NoDataFound</c>,
    /// <c>Dlq</c> — выбросить исключение.
    /// </param>
    /// <param name="templates">Шаблоны извлечения данных (применяются по порядку).</param>
    /// <returns>Экземпляр <see cref="PdfParserService"/>.</returns>
    private static PdfParserService CreateService(
        string fallbackOnNoMatch,
        params PdfParsingTemplate[] templates) =>
        new(
            Options.Create(new PdfParsingSettings
            {
                RebookingKeyword = "Переторжка",
                FallbackOnNoMatch = fallbackOnNoMatch,
                Templates = [.. templates]
            }),
            NullLogger<PdfParserService>.Instance);

    /// <summary>
    /// Создаёт шаблон с регулярными выражениями номера и ответственного.
    /// </summary>
    /// <param name="name">Имя шаблона.</param>
    /// <param name="numberPattern">Регулярное выражение номера закупки.</param>
    /// <param name="responsiblePattern">Регулярное выражение ФИО ответственного.</param>
    /// <returns>Шаблон парсинга.</returns>
    private static PdfParsingTemplate CreateTemplate(
        string name,
        string numberPattern,
        string responsiblePattern) => new()
        {
            Name = name,
            Fields = new Dictionary<string, PdfFieldPattern>
            {
                ["Number"] = new() { Regex = numberPattern },
                ["Responsible"] = new() { Regex = responsiblePattern }
            }
        };

    /// <summary>
    /// Оба шаблона подходят к документу: используется первый, поэтому номер и ответственный
    /// берутся из него, несмотря на наличие полей второго шаблона.
    /// </summary>
    [Fact]
    public async Task ParseAsync_TwoTemplatesMatchFirst_ReturnsDataFromFirstTemplate()
    {
        // Arrange
        byte[] pdf = PdfTestHelper.CreatePdf(
            $"№ закупки: {FirstNumber}",
            "Ответственный: Иванов И.И.",
            $"Внутренний номер: {SecondNumber}",
            "Куратор: Петров П.П.");

        PdfParserService service = CreateService(
            CreateTemplate("First", FirstNumberPattern, FirstResponsiblePattern),
            CreateTemplate("Second", SecondNumberPattern, SecondResponsiblePattern));

        // Act
        ParseResult result = await service.ParseAsync(pdf);

        // Assert
        Assert.Equal(ParseStatus.Success, result.Status);
        Assert.NotNull(result.Data);
        Assert.Equal(FirstNumber, result.Data!.Number);
        Assert.Equal("Иванов И.И.", result.Data.Responsible);
        Assert.Equal(ProcurementType.Primary, result.Data.Type);
    }

    /// <summary>
    /// Первый шаблон не даёт обязательных полей, поэтому применяется второй.
    /// </summary>
    [Fact]
    public async Task ParseAsync_FirstTemplateWithoutRequiredFields_UsesSecondTemplate()
    {
        // Arrange
        byte[] pdf = PdfTestHelper.CreatePdf(
            "Объявление закупки",
            $"Внутренний номер: {SecondNumber}",
            "Куратор: Петров П.П.");

        PdfParserService service = CreateService(
            CreateTemplate("First", FirstNumberPattern, FirstResponsiblePattern),
            CreateTemplate("Second", SecondNumberPattern, SecondResponsiblePattern));

        // Act
        ParseResult result = await service.ParseAsync(pdf);

        // Assert
        Assert.Equal(ParseStatus.Success, result.Status);
        Assert.NotNull(result.Data);
        Assert.Equal(SecondNumber, result.Data!.Number);
        Assert.Equal("Петров П.П.", result.Data.Responsible);
    }

    /// <summary>
    /// Регулярное выражение с «катастрофическим» бэктрекингом прерывается по таймауту,
    /// поле считается не найденным, и парсер возвращает <see cref="ParseStatus.NoDataFound"/>,
    /// не зависая на обработке документа.
    /// </summary>
    [Fact]
    public async Task ParseAsync_CatastrophicRegex_TimesOutAndReturnsNoDataFound()
    {
        // Arrange: длинная последовательность «a» без «b» в конце провоцирует экспоненциальный бэктрекинг.
        string longLine = new string('a', 64) + "!";
        byte[] pdf = PdfTestHelper.CreatePdf(longLine);

        PdfParserService service = CreateService(
            CreateTemplate("Catastrophic", "^(a+)+b", FirstResponsiblePattern));

        // Act
        ParseResult result = await service.ParseAsync(pdf);

        // Assert
        Assert.Equal(ParseStatus.NoDataFound, result.Status);
        Assert.False(result.IsSuccess);
        Assert.Null(result.Data);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
    }
}
