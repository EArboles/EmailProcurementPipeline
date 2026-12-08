namespace Reporting.Worker;

/// <summary>
/// Фоновый сервис Reporting.Worker.
/// В текущей реализации служит только для поддержания жизненного цикла приложения,
/// так как вся логика обработки сообщений выполняется в консьюмерах MassTransit.
/// </summary>
/// <param name="logger">Логгер.</param>
public class Worker(ILogger<Worker> logger) : BackgroundService
{
    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Reporting.Worker запущен. Ожидание событий из очереди...");

        // Воркер просто "спит", пока приложение не будет остановлено.
        // MassTransit сам управляет обработкой очередей в фоне.
        await Task.Delay(Timeout.Infinite, stoppingToken);
    }
}
