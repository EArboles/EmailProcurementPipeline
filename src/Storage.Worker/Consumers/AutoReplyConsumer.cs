using MassTransit;

using Procurement.Shared.Messages;

namespace Storage.Worker.Consumers;

/// <summary>
/// Обработчик (консьюмер) события <see cref="AutoReplyRequired"/>.
/// Отправляет контрагенту автоответ с указанием причины отклонения письма (ТЗ §3.2.2).
/// </summary>
/// <remarks>
/// На текущем этапе реальная отправка через SMTP не выполняется — консьюмер только логирует факт
/// необходимости отправки автоответа. Точка расширения для реальной рассылки будет добавлена позже.
/// </remarks>
/// <param name="logger">Логгер.</param>
public class AutoReplyConsumer(ILogger<AutoReplyConsumer> logger) : IConsumer<AutoReplyRequired>
{
    /// <inheritdoc />
    public Task Consume(ConsumeContext<AutoReplyRequired> context)
    {
        AutoReplyRequired message = context.Message;

        logger.LogInformation(
            "Требуется автоответ на письмо {MessageId}. Получатель: {RecipientEmail}, причина: {Reason}. Отправка SMTP — заглушка.",
            message.MessageId, message.RecipientEmail, message.Reason);

        return Task.CompletedTask;
    }
}
