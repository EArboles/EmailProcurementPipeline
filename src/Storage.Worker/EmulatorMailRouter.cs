using Procurement.Shared.Interfaces;

namespace Storage.Worker;

/// <summary>
/// Заглушка маршрутизатора писем (MVP) для Storage.Worker (ТЗ §3.2.4).
/// Реального сервера Exchange нет, поэтому перемещение письма в папку лишь логируется,
/// а интерфейс <see cref="IMailRouter"/> спроектирован под будущий коннектор почтового сервера.
/// </summary>
/// <param name="logger">Логгер для записи фактов перемещения письма.</param>
public class EmulatorMailRouter(ILogger<EmulatorMailRouter> logger) : IMailRouter
{
    /// <summary>
    /// Логгер для записи фактов перемещения письма в папку.
    /// </summary>
    private readonly ILogger<EmulatorMailRouter> _logger = logger;

    /// <inheritdoc />
    public Task MoveToFolderAsync(Guid messageId, string folderName, CancellationToken cancellationToken)
    {
        _logger.LogInformation(
            "Эмуляция перемещения письма {MessageId} в папку {FolderName} (Storage.Worker).",
            messageId,
            folderName);

        return Task.CompletedTask;
    }
}
