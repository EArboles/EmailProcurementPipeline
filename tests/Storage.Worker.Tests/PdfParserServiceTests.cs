using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

using Storage.Worker.Configuration;
using Storage.Worker.Models;
using Storage.Worker.Services;

namespace Storage.Worker.Tests;

/// <summary>
/// Юнит-тесты для <see cref="PdfParserService"/>.
/// PDF-документ генерируется в памяти библиотекой QuestPDF, а разбор выполняется
/// по тем же шаблонам регулярных выражений, что заданы в конфигурации (ТЗ §6).
/// </summary>
public sealed class PdfParserServiceTests
{
    /// <summary>
    /// Регулярное выражение номера закупки (как в секции "PdfParsing" из ТЗ §6).
    /// </summary>
    private const string NumberPattern = "№\\s*закупки[:\\s]*(?<value>[\\w-]+)";

    /// <summary>
    /// Регулярное выражение ФИО ответственного (как в секции "PdfParsing" из ТЗ §6).
    /// </summary>
    private const string ResponsiblePattern =
        "Ответственн\\w+[:\\s]*(?<value>[А-ЯЁ][а-яё]+\\s+[А-ЯЁ]\\.\\s*[А-ЯЁ]\\.)";

    /// <summary>
    /// Регулярное выражение срока подачи заявок (как в секции "PdfParsing" из ТЗ §6).
    /// </summary>
    private const string DeadlinePattern = "Срок\\s+подачи[:\\s]*(?<value>\\d{2}\\.\\d{2}\\.\\d{4})";

    /// <summary>
    /// Ключевое слово переторжки (ТЗ §3.2.1, §7.1).
    /// </summary>
    private const string RebookingKeyword = "Переторжка";

    /// <summary>
    /// Номер закупки, используемый в тестовых документах.
    /// </summary>
    private const string ProcurementNumber = "ЗК-2024-00123";

    /// <summary>
    /// ФИО ответственного, используемое в тестовых документах.
    /// </summary>
    private const string Responsible = "Иванов И.И.";

    /// <summary>
    /// Настраивает бесплатную лицензию QuestPDF (обязательна перед генерацией документа).
    /// </summary>
    static PdfParserServiceTests() => QuestPDF.Settings.License = LicenseType.Community;

    /// <summary>
    /// Создаёт тестируемый сервис с настройками по умолчанию и <see cref="NullLogger{T}"/>.
    /// </summary>
    /// <returns>Экземпляр <see cref="PdfParserService"/>.</returns>
    private static PdfParserService CreateService() =>
        new(Options.Create(CreateSettings()), NullLogger<PdfParserService>.Instance);

    /// <summary>
    /// Создаёт настройки парсинга с одним шаблоном "Default" (регулярки из ТЗ §6).
    /// </summary>
    /// <returns>Настройки парсинга PDF.</returns>
    private static PdfParsingSettings CreateSettings() => new()
    {
        RebookingKeyword = RebookingKeyword,
        FallbackOnNoMatch = "Dlq",
        Templates =
        [
            new PdfParsingTemplate
            {
                Name = "Default",
                Fields = new Dictionary<string, PdfFieldPattern>
                {
                    ["Number"] = new() { Regex = NumberPattern },
                    ["Responsible"] = new() { Regex = ResponsiblePattern },
                    ["Deadline"] = new() { Regex = DeadlinePattern }
                }
            }
        ]
    };

    /// <summary>
    /// Генерирует простой PDF-документ в памяти: каждая переданная строка выводится отдельной строкой.
    /// </summary>
    /// <param name="lines">Строки текста документа.</param>
    /// <returns>Содержимое PDF-файла.</returns>
    private static byte[] CreatePdf(params string[] lines) =>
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
    /// Успешный парсинг: в документе есть все поля — возвращается статус <see cref="ParseStatus.Success"/>
    /// с номером, ответственным, сроком и типом <see cref="ProcurementType.Primary"/>.
    /// </summary>
    [Fact]
    public async Task ParseAsync_DocumentWithAllFields_ReturnsSuccessWithParsedData()
    {
        // Arrange
        byte[] pdf = CreatePdf(
            "Объявление закупки",
            $"№ закупки: {ProcurementNumber}",
            $"Ответственный: {Responsible}",
            "Срок подачи: 01.12.2024");

        // Act
        ParseResult result = await CreateService().ParseAsync(pdf);

        // Assert
        Assert.Equal(ParseStatus.Success, result.Status);
        Assert.True(result.IsSuccess);
        Assert.Null(result.ErrorMessage);
        Assert.NotNull(result.Data);
        Assert.Equal(ProcurementNumber, result.Data!.Number);
        Assert.Equal(Responsible, result.Data.Responsible);
        Assert.Equal(new DateOnly(2024, 12, 1), result.Data.Deadline);
        Assert.Equal(ProcurementType.Primary, result.Data.Type);
    }

    /// <summary>
    /// Нет обязательных полей: документ читается, но номер и ответственный не найдены —
    /// возвращается статус <see cref="ParseStatus.NoDataFound"/> с причиной.
    /// </summary>
    [Fact]
    public async Task ParseAsync_DocumentWithoutRequiredFields_ReturnsNoDataFound()
    {
        // Arrange
        byte[] pdf = CreatePdf(
            "Документ без данных о закупке",
            "Просто текст, который не содержит обязательных полей.");

        // Act
        ParseResult result = await CreateService().ParseAsync(pdf);

        // Assert
        Assert.Equal(ParseStatus.NoDataFound, result.Status);
        Assert.False(result.IsSuccess);
        Assert.Null(result.Data);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
    }

    /// <summary>
    /// Битый PDF: файл не открывается и текст не извлекается —
    /// возвращается статус <see cref="ParseStatus.InvalidDocument"/> (без выброса исключения).
    /// </summary>
    [Fact]
    public async Task ParseAsync_CorruptedDocument_ReturnsInvalidDocument()
    {
        // Arrange: произвольные байты, не являющиеся PDF.
        byte[] corrupted = Encoding.UTF8.GetBytes("это не PDF, а обычный текст");

        // Act
        ParseResult result = await CreateService().ParseAsync(corrupted);

        // Assert
        Assert.Equal(ParseStatus.InvalidDocument, result.Status);
        Assert.False(result.IsSuccess);
        Assert.Null(result.Data);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
    }

    /// <summary>
    /// Переторжка: при наличии ключевого слова в документе тип закупки определяется
    /// как <see cref="ProcurementType.Rebooking"/> (ТЗ §3.2.1, §7.1).
    /// </summary>
    [Fact]
    public async Task ParseAsync_DocumentWithRebookingKeyword_ReturnsRebookingType()
    {
        // Arrange
        byte[] pdf = CreatePdf(
            $"Переторжка по закупке {ProcurementNumber}",
            $"№ закупки: {ProcurementNumber}",
            $"Ответственный: {Responsible}",
            "Срок подачи: 01.12.2024");

        // Act
        ParseResult result = await CreateService().ParseAsync(pdf);

        // Assert
        Assert.Equal(ParseStatus.Success, result.Status);
        Assert.NotNull(result.Data);
        Assert.Equal(ProcurementType.Rebooking, result.Data!.Type);
        Assert.Equal(ProcurementNumber, result.Data.Number);
    }
}
