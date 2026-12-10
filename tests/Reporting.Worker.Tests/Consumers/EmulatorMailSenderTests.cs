using MassTransit;
using Microsoft.Extensions.Logging;
using Moq;
using Procurement.Shared.Messages;
using Reporting.Worker.Consumers;

namespace Reporting.Worker.Tests.Consumers;

/// <summary>
/// Юнит-тесты <see cref="EmulatorMailSender"/>: эмулятор рассылки не отправляет письмо,
/// а только логирует тему, получателей и путь к PDF-дайджесту (ТЗ §3.3.3).
/// </summary>
public sealed class EmulatorMailSenderTests
{
    /// <summary>Тема сводного письма из события.</summary>
    private const string Subject = "Дайджест закупок за 10.12.2024";

    /// <summary>Получатель сводного письма.</summary>
    private const string Recipient = "ivanov@home-domain.local";

    /// <summary>Путь к PDF-дайджесту.</summary>
    private const string DigestPath = @"C:\Data\Procurement\digests\2024-12-10.pdf";

    /// <summary>
    /// Создаёт контекст обработки события с заданными получателями.
    /// </summary>
    /// <param name="recipients">Получатели сводного письма.</param>
    /// <returns>Мок контекста MassTransit.</returns>
    private static Mock<ConsumeContext<DigestReady>> CreateContext(params string[] recipients)
    {
        Mock<ConsumeContext<DigestReady>> contextMock = new();
        contextMock.SetupGet(context => context.Message).Returns(new DigestReady
        {
            DigestPath = DigestPath,
            DigestDate = new DateOnly(2024, 12, 10),
            Recipients = [.. recipients],
            Subject = Subject,
            Body = "Уважаемые коллеги, за 10.12.2024 были завершены 2 торгов.",
            OccurredAt = new DateTime(2024, 12, 10, 18, 30, 0, DateTimeKind.Utc),
            CorrelationId = "digest-2024-12-10"
        });

        return contextMock;
    }

    /// <summary>
    /// Обработка события <see cref="DigestReady"/> логирует тему, получателей и путь к PDF.
    /// </summary>
    [Fact]
    public async Task Consume_DigestReady_LogsSubjectRecipientsAndPath()
    {
        // Arrange
        Mock<ILogger<EmulatorMailSender>> loggerMock = new();
        EmulatorMailSender sender = new(loggerMock.Object);

        // Act
        await sender.Consume(CreateContext(Recipient, "petrova@home-domain.local").Object);

        // Assert
        loggerMock.Verify(
            logger => logger.Log(
                LogLevel.Information,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((state, _) => state.ToString()!.Contains(Subject, StringComparison.Ordinal)
                                                  && state.ToString()!.Contains(Recipient, StringComparison.Ordinal)
                                                  && state.ToString()!.Contains(DigestPath, StringComparison.Ordinal)),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    /// <summary>
    /// Пустой список получателей не приводит к ошибке: в логе фиксируется «не заданы».
    /// </summary>
    [Fact]
    public async Task Consume_WithoutRecipients_LogsFallbackAndCompletes()
    {
        // Arrange
        Mock<ILogger<EmulatorMailSender>> loggerMock = new();
        EmulatorMailSender sender = new(loggerMock.Object);

        // Act
        await sender.Consume(CreateContext().Object);

        // Assert
        loggerMock.Verify(
            logger => logger.Log(
                LogLevel.Information,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((state, _) => state.ToString()!.Contains("не заданы", StringComparison.Ordinal)),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }
}
