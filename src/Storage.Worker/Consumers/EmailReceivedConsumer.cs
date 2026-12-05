using MassTransit;
using Procurement.Shared.Messages;

namespace Storage.Worker.Consumers;

/// <summary>
/// Обработчик (консьюмер) события <see cref="EmailReceived"/>.
/// Вызывается автоматически, когда в очереди появляется новое сообщение.
/// </summary>
/// <param name="logger">Логгер для записи событий.</param>
public class EmailReceivedConsumer(ILogger<EmailReceivedConsumer> logger) : IConsumer<EmailReceived>
{
    private readonly ILogger<EmailReceivedConsumer> _logger = logger;

    public Task Consume(ConsumeContext<EmailReceived> context)
    {
        var message = context.Message;
        
        _logger.LogInformation("!!! ПОЛУЧЕНО СООБЩЕНИЕ !!!");
        _logger.LogInformation("ID: {MessageId}", message.MessageId);
        _logger.LogInformation("От: {From}", message.From);
        _logger.LogInformation("Тема: {Subject}", message.Subject);
        
        return Task.CompletedTask;
    }
}