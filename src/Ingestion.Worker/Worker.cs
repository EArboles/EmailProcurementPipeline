using System.Text;
using MassTransit;
using Procurement.Shared.Messages;
using Procurement.Shared.Models;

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

        // Формируем тестовое вложение "test.txt" с содержимым "Hello World".
        const string attachmentName = "test.txt";
        const string attachmentContent = "Hello World";
        byte[] attachmentBytes = Encoding.UTF8.GetBytes(attachmentContent);

        // Создаем тестовое сообщение. В теме указан номер закупки по формату из ТЗ §6,
        // чтобы Storage.Worker смог извлечь номер и сохранить вложение на диск.
        var testMessage = new EmailReceived
        {
            MessageId = Guid.NewGuid(),
            From = "ivanov@romashka.ru",
            Subject = "Предложение по закупке ЗК-2024-00123",
            ReceivedAt = DateTime.UtcNow,
            Attachments =
            [
                new EmailAttachment
                {
                    Name = attachmentName,
                    ContentType = "text/plain",
                    SizeBytes = attachmentBytes.Length,
                    Content = attachmentBytes
                }
            ]
        };

        // Отправляем в RabbitMQ
        await _bus.Publish(testMessage, stoppingToken);

        _logger.LogInformation(
            "Сообщение {MessageId} с вложением {AttachmentName} отправлено в RabbitMQ!",
            testMessage.MessageId, attachmentName);

        // Больше ничего не делаем, просто ждем
        await Task.Delay(Timeout.Infinite, stoppingToken);
    }
}