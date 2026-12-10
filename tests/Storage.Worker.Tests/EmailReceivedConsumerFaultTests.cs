using MassTransit;
using Microsoft.Extensions.Logging;
using Moq;
using Procurement.Shared.Messages;
using Storage.Worker.Consumers;

namespace Storage.Worker.Tests;

/// <summary>
/// Юнит-тесты для <see cref="EmailReceivedConsumerFault"/>.
/// Проверяют логирование причины попадания сообщения в DLQ (ТЗ §4.2, §9):
/// как склейку текстов нескольких исключений, так и случай без исключений.
/// </summary>
public sealed class EmailReceivedConsumerFaultTests
{
    /// <summary>
    /// Мок логгера fault-консьюмера.
    /// </summary>
    private readonly Mock<ILogger<EmailReceivedConsumerFault>> _loggerMock = new();

    /// <summary>
    /// Исключения, попавшие в fault-сообщение, логируются одной строкой через разделитель « | ».
    /// </summary>
    [Fact]
    public async Task Consume_FaultWithExceptions_LogsJoinedExceptionMessages()
    {
        // Arrange
        Fault<EmailReceived> fault = new TestFault<EmailReceived>(
            new EmailReceived { MessageId = Guid.NewGuid() },
            [
                new TestExceptionInfo("Ошибка первая"),
                new TestExceptionInfo("Ошибка вторая")
            ]);

        EmailReceivedConsumerFault consumer = new(_loggerMock.Object);

        // Act
        await consumer.Consume(CreateConsumeContext(fault).Object);

        // Assert
        _loggerMock.Verify(
            logger => logger.Log(
                LogLevel.Error,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((state, _) => LogContainsAll(state, "Ошибка первая", "Ошибка вторая", " | ")),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    /// <summary>
    /// Fault-сообщение без исключений логируется с причиной по умолчанию «причина не указана».
    /// </summary>
    [Fact]
    public async Task Consume_FaultWithoutExceptions_LogsDefaultReason()
    {
        // Arrange
        Fault<EmailReceived> fault = new TestFault<EmailReceived>(
            new EmailReceived { MessageId = Guid.NewGuid() },
            []);

        EmailReceivedConsumerFault consumer = new(_loggerMock.Object);

        // Act
        await consumer.Consume(CreateConsumeContext(fault).Object);

        // Assert
        _loggerMock.Verify(
            logger => logger.Log(
                LogLevel.Error,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((state, _) => LogContainsAll(state, "причина не указана")),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    /// <summary>
    /// Проверяет, что текст записи лога содержит все ожидаемые фрагменты.
    /// Вынесено в отдельный метод: <see cref="It.Is{TValue}"/> принимает дерево выражения.
    /// </summary>
    /// <param name="state">Состояние записи лога.</param>
    /// <param name="fragments">Ожидаемые фрагменты сообщения.</param>
    /// <returns><c>true</c>, если все фрагменты присутствуют в сообщении.</returns>
    private static bool LogContainsAll(object state, params string[] fragments)
    {
        string text = state.ToString()!;

        return fragments.All(fragment => text.Contains(fragment, StringComparison.Ordinal));
    }

    /// <summary>
    /// Создаёт мок <see cref="ConsumeContext{T}"/> для fault-сообщения.
    /// </summary>
    /// <param name="fault">Fault-сообщение, которое вернёт <c>context.Message</c>.</param>
    /// <returns>Настроенный мок контекста MassTransit.</returns>
    private static Mock<ConsumeContext<Fault<EmailReceived>>> CreateConsumeContext(Fault<EmailReceived> fault)
    {
        Mock<ConsumeContext<Fault<EmailReceived>>> contextMock = new();
        contextMock.SetupGet(context => context.Message).Returns(fault);
        return contextMock;
    }

    /// <summary>
    /// Тестовая реализация интерфейса <see cref="Fault{T}"/>: в MassTransit 8.3 контракты
    /// являются интерфейсами без публичных реализаций с конструкторами.
    /// </summary>
    /// <typeparam name="T">Тип исходного сообщения.</typeparam>
    /// <param name="message">Исходное сообщение, вызвавшее ошибку.</param>
    /// <param name="exceptions">Исключения, возникшие при обработке сообщения.</param>
    private sealed class TestFault<T>(T message, ExceptionInfo[] exceptions) : Fault<T>
        where T : class
    {
        /// <inheritdoc />
        public T Message { get; } = message;

        /// <inheritdoc />
        public Guid FaultId { get; } = Guid.NewGuid();

        /// <inheritdoc />
        public Guid? FaultedMessageId { get; } = null;

        /// <inheritdoc />
        public DateTime Timestamp { get; } = DateTime.UtcNow;

        /// <inheritdoc />
        public ExceptionInfo[] Exceptions { get; } = exceptions;

        /// <inheritdoc />
        public HostInfo Host { get; } = null!;

        /// <inheritdoc />
        public string[] FaultMessageTypes { get; } = [];
    }

    /// <summary>
    /// Тестовая реализация интерфейса <see cref="ExceptionInfo"/> с заданным текстом ошибки.
    /// </summary>
    /// <param name="message">Текст исключения.</param>
    private sealed class TestExceptionInfo(string message) : ExceptionInfo
    {
        /// <inheritdoc />
        public string ExceptionType { get; } = "System.InvalidOperationException";

        /// <inheritdoc />
        public ExceptionInfo? InnerException { get; } = null;

        /// <inheritdoc />
        public string StackTrace { get; } = string.Empty;

        /// <inheritdoc />
        public string Message { get; } = message;

        /// <inheritdoc />
        public string Source { get; } = string.Empty;

        /// <inheritdoc />
        public IDictionary<string, object>? Data { get; } = null;
    }
}
