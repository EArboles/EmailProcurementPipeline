namespace Ingestion.Worker;

public class Worker : BackgroundService
{
    private readonly ILogger<Worker> _logger;

    public Worker(ILogger<Worker> logger)
    {
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Ingestion.Worker запущен и готов к работе!");
        
        while (!stoppingToken.IsCancellationRequested)
        {
            _logger.LogInformation("Ждем новых писем... {time}", DateTimeOffset.Now);
            await Task.Delay(5000, stoppingToken); // Ждем 5 секунд
        }
    }
}