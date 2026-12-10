using MassTransit;

using Procurement.Shared.Interfaces;
using Procurement.Shared.Messages;

namespace Ingestion.Worker;

/// <summary>
/// Фоновый сервис, который читает письма из почтового источника (<see cref="IMailSource"/>)
/// и публикует их в шину RabbitMQ в виде событий <see cref="EmailReceived"/>.
/// </summary>
/// <param name="logger">Логгер для записи событий.</param>
/// <param name="bus">Шина для публикации сообщений.</param>
/// <param name="mailSource">Источник входящих писем.</param>
public class Worker(ILogger<Worker> logger, IBus bus, IMailSource mailSource) : BackgroundService
{
    private readonly ILogger<Worker> _logger = logger;
    private readonly IBus _bus = bus;
    private readonly IMailSource _mailSource = mailSource;

    /// <inheritdoc />
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => RunAsync(stoppingToken);

    /// <summary>
    /// Читает письма из источника и публикует их в шину до исчерпания источника
    /// либо до отмены операции. Вынесен из <see cref="ExecuteAsync"/> в публичный метод,
    /// чтобы логику можно было покрыть тестами без запуска хоста.
    /// </summary>
    /// <param name="stoppingToken">Токен отмены операции.</param>
    /// <returns>Задача, завершающаяся после исчерпания источника или отмены.</returns>
    public async Task RunAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Ingestion.Worker запущен. Чтение писем из источника...");

        try
        {
            await foreach (EmailReceived message in _mailSource.ReadAsync(stoppingToken))
            {
                // Сквозная трассировка (ТЗ §4.4): CorrelationId письма помещается в LogContext,
                // чтобы лог публикации содержал тот же идентификатор, что увидит Storage.Worker.
                // Имя типа указано полностью: MassTransit содержит собственный класс LogContext.
                using (Serilog.Context.LogContext.PushProperty("CorrelationId", message.CorrelationId ?? message.MessageId.ToString()))
                {
                    await _bus.Publish(message, stoppingToken);
                    _logger.LogInformation(
                        "Опубликовано письмо {Subject} (MessageId: {MessageId}, OccurredAt: {OccurredAt})",
                        message.Subject,
                        message.MessageId,
                        message.OccurredAt);
                }
            }

            _logger.LogInformation("Источник писем исчерпан. Ожидание новых писем...");
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            _logger.LogInformation("Чтение писем остановлено по запросу завершения работы.");
            return;
        }

        // Источник закончился — больше ничего не делаем, просто ждём.
        await Task.Delay(Timeout.Infinite, stoppingToken);
    }
}
