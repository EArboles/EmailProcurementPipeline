using MassTransit;

using Procurement.Shared.Messages;

namespace Storage.Worker.Consumers;

/// <summary>
/// Обработчик ошибок (fault consumer) для события <see cref="EmailReceived"/>.
/// Вызывается MassTransit, когда сообщение исчерпало все попытки Retry и было перемещено
/// в Dead Letter Queue (DLQ), и служит для логирования причины попадания сообщения в DLQ (ТЗ §4.2, §9).
/// </summary>
/// <param name="logger">Логгер.</param>
public class EmailReceivedConsumerFault(ILogger<EmailReceivedConsumerFault> logger) : IConsumer<Fault<EmailReceived>>
{
    /// <inheritdoc />
    public Task Consume(ConsumeContext<Fault<EmailReceived>> context)
    {
        // Fault<T> содержит список исключений, возникших при обработке сообщения.
        // Собираем их тексты в одну строку для человекочитаемого лога.
        string exceptionMessage = context.Message.Exceptions.Length > 0
            ? string.Join(" | ", context.Message.Exceptions.Select(exception => exception.Message))
            : "причина не указана";

        logger.LogError("Сообщение ушло в DLQ. Причина: {ExceptionMessage}", exceptionMessage);

        return Task.CompletedTask;
    }
}
