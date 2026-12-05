namespace Storage.Worker;

/// <summary>
/// Фоновый сервис Storage.Worker. 
/// В текущей реализации служит только для поддержания жизненного цикла приложения, 
/// так как вся логика обработки сообщений выполняется в консьюмерах MassTransit.
/// </summary>
/// <param name="logger">Логгер (оставлен для будущих расширений).</param>
public class Worker(ILogger<Worker> logger) : BackgroundService
{
    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Воркер просто "спит", пока приложение не будет остановлено.
        // МассТранзит сам управляет обработкой очередей в фоне.
        await Task.Delay(Timeout.Infinite, stoppingToken);
    }
}