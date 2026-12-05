using MassTransit;
using Microsoft.EntityFrameworkCore;
using Procurement.Shared.Messages;
using Storage.Worker.Data;
using Storage.Worker.Data.Entities;

namespace Storage.Worker.Consumers;

/// <summary>
/// Обработчик (консьюмер) события <see cref="EmailReceived"/>.
/// Выполняет идемпотентное сохранение метаданных письма в базу данных.
/// </summary>
/// <param name="logger">Логгер.</param>
/// <param name="dbContext">Контекст базы данных.</param>
public class EmailReceivedConsumer(ILogger<EmailReceivedConsumer> logger, StorageDbContext dbContext) : IConsumer<EmailReceived>
{
    /// <inheritdoc />
    public async Task Consume(ConsumeContext<EmailReceived> context)
    {
        var message = context.Message;
        
        logger.LogInformation("Получено сообщение {MessageId}. Проверка на дубликат...", message.MessageId);

        // 1. Проверка идемпотентности: ищем письмо по MessageId
        bool alreadyExists = await dbContext.Emails.AnyAsync(e => e.MessageId == message.MessageId, context.CancellationToken);

        if (alreadyExists)
        {
            logger.LogWarning("Письмо {MessageId} уже было обработано ранее. Пропускаем.", message.MessageId);
            return; // Выходим, чтобы не создавать дубликат
        }

        // 2. Если письма нет — сохраняем в БД
        var emailEntity = new EmailEntity
        {
            MessageId = message.MessageId,
            FromAddress = message.From,
            Subject = message.Subject,
            ReceivedAt = message.ReceivedAt,
            Status = "Processed",
            ProcessedAt = DateTime.UtcNow
        };

        dbContext.Emails.Add(emailEntity);
        await dbContext.SaveChangesAsync(context.CancellationToken);

        logger.LogInformation("Письмо {MessageId} успешно сохранено в базу данных!", message.MessageId);
    }
}