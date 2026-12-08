using Procurement.Shared.Interfaces;

namespace Ingestion.Worker;

/// <summary>
/// Заглушка маршрутизатора писем (MVP). Реального сервера Exchange нет,
/// поэтому перемещение лишь логируется, а интерфейс спроектирован под будущий коннектор.
/// </summary>
/// <param name="logger">Логгер для записи фактов перемещения.</param>
public class EmulatorMailRouter(ILogger<EmulatorMailRouter> logger) : IMailRouter
{
    private readonly ILogger<EmulatorMailRouter> _logger = logger;

    /// <inheritdoc />
    public Task MoveToFolderAsync(Guid messageId, string folderName, CancellationToken cancellationToken)
    {
        _logger.LogInformation(
            "Эмуляция перемещения письма {MessageId} в папку {FolderName}",
            messageId,
            folderName);
            
        return Task.CompletedTask;
    }
}
