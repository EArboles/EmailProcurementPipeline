using MassTransit;
using Procurement.Shared.Messages;

namespace Reporting.Worker.Consumers;

/// <summary>
/// Эмулятор отправки сводного письма с дайджестом (ТЗ §3.3.3): реальная отправка по SMTP
/// не выполняется, факт отправки только логируется (тема, получатели, путь к PDF).
/// </summary>
/// <param name="logger">Логгер.</param>
public class EmulatorMailSender(ILogger<EmulatorMailSender> logger) : IConsumer<DigestReady>
{
    /// <inheritdoc />
    public Task Consume(ConsumeContext<DigestReady> context)
    {
        DigestReady message = context.Message;

        string recipients = message.Recipients.Count == 0
            ? "не заданы"
            : string.Join(", ", message.Recipients);

        using IDisposable logScope = Serilog.Context.LogContext.PushProperty("CorrelationId", message.CorrelationId);

        logger.LogInformation(
            "Письмо-дайджест отправлено (эмуляция). Тема: {Subject}, получатели: {Recipients}, "
            + "вложение: {DigestPath}. Текст: {Body}",
            message.Subject, recipients, message.DigestPath, message.Body);

        return Task.CompletedTask;
    }
}
