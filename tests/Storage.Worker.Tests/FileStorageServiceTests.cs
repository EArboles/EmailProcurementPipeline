using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Storage.Worker.Configuration;
using Storage.Worker.Services;

namespace Storage.Worker.Tests;

/// <summary>
/// Набор юнит-тестов для <see cref="FileStorageService"/>.
/// Проверяет формирование путей согласно ТЗ (§3.2.2, §3.2.3, §7.2),
/// очистку недопустимых символов и создание каталогов.
/// </summary>
public sealed class FileStorageServiceTests : IDisposable
{
    /// <summary>
    /// Временный корневой каталог, уникальный для каждого теста.
    /// </summary>
    private readonly string _rootPath;

    /// <summary>
    /// Тестируемый сервис, настроенный на временную директорию.
    /// </summary>
    private readonly FileStorageService _service;

    /// <summary>
    /// Инициализирует временную директорию и создаёт тестируемый сервис.
    /// </summary>
    public FileStorageServiceTests()
    {
        // Корневой путь намеренно указываем как ещё не существующий каталог,
        // чтобы покрыть сценарий создания директорий с нуля.
        _rootPath = Path.Combine(Path.GetTempPath(), "FileStorageServiceTests", Guid.NewGuid().ToString("N"));

        IOptions<StorageSettings> options = Options.Create(new StorageSettings { RootPath = _rootPath });

        // Настоящий логгер в юнит-тестах не нужен — используем NullLogger.
        _service = new FileStorageService(options, NullLogger<FileStorageService>.Instance, TimeProvider.System);
    }

    /// <summary>
    /// Удаляет временную директорию после каждого теста.
    /// </summary>
    public void Dispose()
    {
        if (Directory.Exists(_rootPath))
        {
            try
            {
                Directory.Delete(_rootPath, recursive: true);
            }
            catch (IOException)
            {
                // Не роняем тест из-за временных блокировок ФС при очистке.
            }
        }
    }

    /// <summary>
    /// Создаёт поток с содержимым файла заданного размера для эмуляции вложения.
    /// </summary>
    /// <param name="content">Текстовое содержимое файла.</param>
    /// <returns>Открытый на чтение <see cref="MemoryStream"/>.</returns>
    private static MemoryStream CreateStream(string content = "PDF-содержимое вложения")
        => new(Encoding.UTF8.GetBytes(content));

    /// <summary>
    /// Первичная закупка: путь должен быть {Год}/{Номер}/{Контрагент}/имя_файла (ТЗ §3.2.2).
    /// </summary>
    [Fact]
    public async Task SaveAttachmentAsync_PrimaryProcurement_SavesToYearNumberContractorFolder()
    {
        // Arrange
        const string procurementNumber = "ЗК-2024-00123";
        const string contractorName = "ООО Ромашка";
        const string fileName = "proposal.pdf";
        const string content = "содержимое предложения";
        string expectedPath = Path.Combine(_rootPath, "2024", procurementNumber, contractorName, fileName);

        // Act
        await using MemoryStream stream = CreateStream(content);
        string actualPath = await _service.SaveAttachmentAsync(
            procurementNumber, contractorName, isRebooking: false, stream, fileName);

        // Assert
        Assert.Equal(expectedPath, actualPath);
        Assert.True(File.Exists(actualPath), "Файл должен быть сохранён по ожидаемому пути.");
        Assert.Equal(content, await File.ReadAllTextAsync(actualPath));
    }

    /// <summary>
    /// Переторжка: путь должен содержать подкаталог "Переторжка" (ТЗ §3.2.3, §7.2).
    /// </summary>
    [Fact]
    public async Task SaveAttachmentAsync_Rebooking_SavesToRebookingSubfolder()
    {
        // Arrange
        const string procurementNumber = "ЗК-2024-00123";
        const string contractorName = "ООО Ромашка";
        const string fileName = "proposal.pdf";
        string expectedPath = Path.Combine(
            _rootPath, "2024", procurementNumber, "Переторжка", contractorName, fileName);

        // Act
        await using MemoryStream stream = CreateStream();
        string actualPath = await _service.SaveAttachmentAsync(
            procurementNumber, contractorName, isRebooking: true, stream, fileName);

        // Assert
        Assert.Equal(expectedPath, actualPath);
        Assert.True(File.Exists(actualPath), "Файл переторжки должен быть сохранён в подкаталог 'Переторжка'.");
    }

    /// <summary>
    /// Вложения первичной закупки и переторжки не должны смешиваться в одной папке (ТЗ §7.2).
    /// </summary>
    [Fact]
    public async Task SaveAttachmentAsync_PrimaryAndRebooking_UseDifferentFolders()
    {
        // Arrange
        const string procurementNumber = "ЗК-2024-00123";
        const string contractorName = "ООО Ромашка";
        const string fileName = "proposal.pdf";

        // Act
        await using (MemoryStream primaryStream = CreateStream("первичная"))
        {
            await _service.SaveAttachmentAsync(
                procurementNumber, contractorName, isRebooking: false, primaryStream, fileName);
        }

        await using (MemoryStream rebookingStream = CreateStream("переторжка"))
        {
            await _service.SaveAttachmentAsync(
                procurementNumber, contractorName, isRebooking: true, rebookingStream, fileName);
        }

        string primaryDirectory = Path.Combine(_rootPath, "2024", procurementNumber, contractorName);
        string rebookingDirectory = Path.Combine(
            _rootPath, "2024", procurementNumber, "Переторжка", contractorName);

        // Assert
        Assert.NotEqual(primaryDirectory, rebookingDirectory);
        Assert.True(Directory.Exists(primaryDirectory));
        Assert.True(Directory.Exists(rebookingDirectory));
    }

    /// <summary>
    /// Недопустимые для файловой системы символы в имени файла заменяются на "_".
    /// </summary>
    [Fact]
    public async Task SaveAttachmentAsync_SanitizesInvalidCharactersInFileName()
    {
        // Arrange
        const string procurementNumber = "ЗК-2024-00123";
        const string contractorName = "ООО Ромашка";
        const string fileName = "file/name.pdf";
        string expectedPath = Path.Combine(
            _rootPath, "2024", procurementNumber, contractorName, "file_name.pdf");

        // Act
        await using MemoryStream stream = CreateStream();
        string actualPath = await _service.SaveAttachmentAsync(
            procurementNumber, contractorName, isRebooking: false, stream, fileName);

        // Assert
        Assert.Equal(expectedPath, actualPath);
        Assert.Equal("file_name.pdf", Path.GetFileName(actualPath));
        Assert.True(File.Exists(expectedPath));
    }

    /// <summary>
    /// Недопустимые символы в имени контрагента также очищаются при формировании пути.
    /// </summary>
    [Fact]
    public async Task SaveAttachmentAsync_SanitizesInvalidCharactersInContractorName()
    {
        // Arrange
        const string procurementNumber = "ЗК-2024-00123";
        const string contractorName = "ООО:Ромашка";
        const string fileName = "proposal.pdf";
        string expectedPath = Path.Combine(
            _rootPath, "2024", procurementNumber, "ООО_Ромашка", fileName);

        // Act
        await using MemoryStream stream = CreateStream();
        string actualPath = await _service.SaveAttachmentAsync(
            procurementNumber, contractorName, isRebooking: false, stream, fileName);

        // Assert
        Assert.Equal(expectedPath, actualPath);
        Assert.True(File.Exists(actualPath));
    }

    /// <summary>
    /// Каталоги создаются автоматически, даже если корневой путь ещё не существует.
    /// </summary>
    [Fact]
    public async Task SaveAttachmentAsync_CreatesDirectoriesWhenTheyDoNotExist()
    {
        // Arrange
        const string procurementNumber = "ЗК-2024-00123";
        const string contractorName = "ООО Ромашка";
        const string fileName = "proposal.pdf";
        string expectedDirectory = Path.Combine(_rootPath, "2024", procurementNumber, contractorName);

        // До вызова сервиса ни корневой, ни вложенные каталоги не существуют.
        Assert.False(Directory.Exists(_rootPath));
        Assert.False(Directory.Exists(expectedDirectory));

        // Act
        await using MemoryStream stream = CreateStream();
        string actualPath = await _service.SaveAttachmentAsync(
            procurementNumber, contractorName, isRebooking: false, stream, fileName);

        // Assert
        Assert.True(Directory.Exists(_rootPath), "Корневой каталог должен быть создан.");
        Assert.True(Directory.Exists(expectedDirectory), "Вложенные каталоги должны быть созданы.");
        Assert.True(File.Exists(actualPath));
    }
    /// <summary>
    /// Объявление закупки: пустой contractorName означает сохранение в корень папки закупки
    /// без подкаталога контрагента — {Год}/{Номер}/имя_файла (ТЗ §3.2.1).
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task SaveAttachmentAsync_EmptyContractorName_SavesToProcurementRootFolder(string contractorName)
    {
        // Arrange
        const string procurementNumber = "ЗК-2024-00123";
        const string fileName = "documentation.pdf";
        string expectedPath = Path.Combine(_rootPath, "2024", procurementNumber, fileName);

        // Act
        await using MemoryStream stream = CreateStream();
        string actualPath = await _service.SaveAttachmentAsync(
            procurementNumber, contractorName, isRebooking: false, stream, fileName);

        // Assert
        Assert.Equal(expectedPath, actualPath);
        Assert.True(File.Exists(actualPath));
    }

    /// <summary>
    /// Переторжка без контрагента: путь {Год}/{Номер}/Переторжка/имя_файла (ТЗ §3.2.3, §7.2).
    /// </summary>
    [Fact]
    public async Task SaveAttachmentAsync_RebookingWithEmptyContractorName_SavesToRebookingFolder()
    {
        // Arrange
        const string procurementNumber = "ЗК-2024-00123";
        const string fileName = "documentation.pdf";
        string expectedPath = Path.Combine(_rootPath, "2024", procurementNumber, "Переторжка", fileName);

        // Act
        await using MemoryStream stream = CreateStream();
        string actualPath = await _service.SaveAttachmentAsync(
            procurementNumber, string.Empty, isRebooking: true, stream, fileName);

        // Assert
        Assert.Equal(expectedPath, actualPath);
        Assert.True(File.Exists(actualPath));
    }

    /// <summary>
    /// Файл с тем же именем и другим содержимым не перезаписывается:
    /// новая версия сохраняется с суффиксом «(1)», обе версии остаются на диске.
    /// </summary>
    [Fact]
    public async Task SaveAttachmentAsync_ExistingFileNameWithDifferentContent_AddsSuffixAndKeepsBothVersions()
    {
        // Arrange
        const string procurementNumber = "ЗК-2024-00123";
        const string contractorName = "ООО Ромашка";
        const string fileName = "proposal.pdf";
        const string firstContent = "первая версия документа";
        const string secondContent = "вторая версия документа";

        string directory = Path.Combine(_rootPath, "2024", procurementNumber, contractorName);
        string expectedSecondPath = Path.Combine(directory, "proposal (1).pdf");

        // Act
        await using (MemoryStream firstStream = CreateStream(firstContent))
        {
            await _service.SaveAttachmentAsync(
                procurementNumber, contractorName, isRebooking: false, firstStream, fileName);
        }

        string actualSecondPath;
        await using (MemoryStream secondStream = CreateStream(secondContent))
        {
            actualSecondPath = await _service.SaveAttachmentAsync(
                procurementNumber, contractorName, isRebooking: false, secondStream, fileName);
        }

        // Assert: первая версия не потеряна, вторая сохранена под уникальным именем.
        Assert.Equal(expectedSecondPath, actualSecondPath);
        Assert.Equal(firstContent, await File.ReadAllTextAsync(Path.Combine(directory, fileName)));
        Assert.Equal(secondContent, await File.ReadAllTextAsync(actualSecondPath));
        Assert.Equal(2, Directory.GetFiles(directory).Length);
    }

    /// <summary>
    /// Повторное сохранение того же содержимого (идемпотентная повторная доставка письма)
    /// не создаёт новый файл: возвращается путь к уже сохранённому файлу.
    /// </summary>
    [Fact]
    public async Task SaveAttachmentAsync_ExistingFileWithSameContent_ReturnsExistingPathWithoutDuplicate()
    {
        // Arrange
        const string procurementNumber = "ЗК-2024-00123";
        const string contractorName = "ООО Ромашка";
        const string fileName = "proposal.pdf";
        const string content = "одинаковое содержимое";

        string directory = Path.Combine(_rootPath, "2024", procurementNumber, contractorName);
        string expectedPath = Path.Combine(directory, fileName);

        // Act
        string firstPath;
        await using (MemoryStream firstStream = CreateStream(content))
        {
            firstPath = await _service.SaveAttachmentAsync(
                procurementNumber, contractorName, isRebooking: false, firstStream, fileName);
        }

        string secondPath;
        await using (MemoryStream secondStream = CreateStream(content))
        {
            secondPath = await _service.SaveAttachmentAsync(
                procurementNumber, contractorName, isRebooking: false, secondStream, fileName);
        }

        // Assert: путь тот же, дубликата нет.
        Assert.Equal(expectedPath, firstPath);
        Assert.Equal(firstPath, secondPath);
        Assert.Single(Directory.GetFiles(directory));
        Assert.Equal(content, await File.ReadAllTextAsync(firstPath));
    }

    /// <summary>
    /// Если в номере закупки нет года (19xx/20xx), год в пути берётся из поставщика времени:
    /// при виртуальном 2031 годе файл сохраняется в каталог <c>2031</c>.
    /// </summary>
    [Fact]
    public async Task SaveAttachmentAsync_NumberWithoutYear_UsesYearFromTimeProvider()
    {
        // Arrange: виртуальное время — 2031 год, номер закупки без года.
        FakeTimeProvider timeProvider = new(new DateTimeOffset(2031, 2, 3, 10, 0, 0, TimeSpan.Zero));
        IOptions<StorageSettings> options = Options.Create(new StorageSettings { RootPath = _rootPath });
        FileStorageService service = new(options, NullLogger<FileStorageService>.Instance, timeProvider);

        const string procurementNumber = "Без-года";
        const string contractorName = "ООО Ромашка";
        const string fileName = "proposal.pdf";
        string expectedPath = Path.Combine(_rootPath, "2031", procurementNumber, contractorName, fileName);

        // Act
        await using MemoryStream stream = CreateStream();
        string actualPath = await service.SaveAttachmentAsync(
            procurementNumber, contractorName, isRebooking: false, stream, fileName);

        // Assert
        Assert.Equal(expectedPath, actualPath);
        Assert.True(File.Exists(actualPath), "Файл должен быть сохранён в каталог виртуального года.");
    }


}
