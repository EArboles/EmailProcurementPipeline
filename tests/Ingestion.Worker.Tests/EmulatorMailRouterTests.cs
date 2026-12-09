using Microsoft.Extensions.Logging;
using Moq;

namespace Ingestion.Worker.Tests;

/// <summary>
/// Юнит-тесты для <see cref="EmulatorMailRouter"/>.
/// Реального сервера Exchange нет, поэтому проверяется, что перемещение завершается успешно
/// и факт перемещения фиксируется в структурированном логе (ТЗ §3.1.1).
/// </summary>
public sealed class EmulatorMailRouterTests
{
    /// <summary>
    /// Перемещение письма в папку завершается успешно, а лог содержит
    /// идентификатор письма и имя целевой папки на уровне <see cref="LogLevel.Information"/>.
    /// </summary>
    [Fact]
    public async Task MoveToFolderAsync_ValidArguments_CompletesAndLogsInformation()
    {
        // Arrange
        Mock<ILogger<EmulatorMailRouter>> loggerMock = new();
        EmulatorMailRouter router = new(loggerMock.Object);
        Guid messageId = Guid.NewGuid();
        const string folderName = "КИМ";

        // Act
        await router.MoveToFolderAsync(messageId, folderName, CancellationToken.None);

        // Assert
        loggerMock.Verify(
            logger => logger.Log(
                LogLevel.Information,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((state, _) => LogContains(state, messageId, folderName)),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    /// <summary>
    /// Проверяет, что текст записи лога содержит идентификатор письма и имя папки.
    /// Вынесено в отдельный метод: <see cref="It.Is{TValue}"/> принимает дерево выражения,
    /// поэтому лямбда с телом оператора в него не подходит.
    /// </summary>
    /// <param name="state">Состояние записи лога (структурированные параметры).</param>
    /// <param name="messageId">Ожидаемый идентификатор письма.</param>
    /// <param name="folderName">Ожидаемое имя папки.</param>
    /// <returns><c>true</c>, если оба значения присутствуют в сообщении лога.</returns>
    private static bool LogContains(object state, Guid messageId, string folderName)
    {
        string text = state.ToString()!;

        return text.Contains(messageId.ToString(), StringComparison.Ordinal)
            && text.Contains(folderName, StringComparison.Ordinal);
    }

    /// <summary>
    /// Метод не реагирует на уже отменённый токен: заглушка перемещения не выполняет
    /// асинхронной работы и всегда завершается успешно.
    /// </summary>
    [Fact]
    public async Task MoveToFolderAsync_CancelledToken_CompletesSuccessfully()
    {
        // Arrange
        Mock<ILogger<EmulatorMailRouter>> loggerMock = new();
        EmulatorMailRouter router = new(loggerMock.Object);
        using CancellationTokenSource cancellation = new();
        await cancellation.CancelAsync();

        // Act
        Task moveTask = router.MoveToFolderAsync(Guid.NewGuid(), "Архив", cancellation.Token);

        // Assert
        await moveTask;
        Assert.True(moveTask.IsCompletedSuccessfully);
    }
}
