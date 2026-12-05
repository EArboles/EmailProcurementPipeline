using MassTransit;
using Procurement.Shared.Messages;

namespace Ingestion.Worker;

/// <summary>
/// Фоновый сервис, который имитирует получение писем и отправляет их в RabbitMQ.
/// </summary>
/// <param name="logger">Логгер для записи событий.</param>
/// <param name="bus">Шина для публикации сообщений.</param>
public class Worker(ILogger<Worker> logger, IBus bus) : BackgroundService
{
    private readonly ILogger<Worker> _logger = logger;
    private readonly IBus _bus = bus;

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Ingestion.Worker запущен и готов к работе!");
        
        // Создаем тестовое сообщение
        var testMessage = new EmailReceived
        {
            MessageId = Guid.NewGuid(),
            From = "test@example.com",
            Subject = "Тестовое письмо из Ingestion",
            ReceivedAt = DateTime.UtcNow
        };

        // Отправляем в RabbitMQ
        await _bus.Publish(testMessage, stoppingToken);
        
        _logger.LogInformation("Сообщение {MessageId} отправлено в RabbitMQ!", testMessage.MessageId);

        // Больше ничего не делаем, просто ждем
        await Task.Delay(Timeout.Infinite, stoppingToken);
    }
}