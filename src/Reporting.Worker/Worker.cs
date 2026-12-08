namespace Reporting.Worker;

/// <summary>
/// Фоновый сервис Reporting.Worker.
/// В текущей реализации служит только для поддержания жизненного цикла приложения:
/// формирование итоговых отчётов выполняет задача Quartz.NET <c>ProcurementReportJob</c>
/// (см. <see cref="Reporting.Worker.Jobs.ProcurementReportJob"/>), которая запускается по расписанию.
/// </summary>
/// <param name="logger">Логгер.</param>
public class Worker(ILogger<Worker> logger) : BackgroundService
{
    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Reporting.Worker запущен. Ожидание расписания формирования отчётов...");

        // Воркер просто "спит", пока приложение не будет остановлено.
        // Планировщик Quartz (QuartzHostedService) сам управляет выполнением задач в фоне.
        await Task.Delay(Timeout.Infinite, stoppingToken);
    }
}
