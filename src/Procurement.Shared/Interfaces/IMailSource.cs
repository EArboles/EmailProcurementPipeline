using Procurement.Shared.Messages;

namespace Procurement.Shared.Interfaces;

/// <summary>
/// Абстракция почтового источника входящих писем (ТЗ §3.1.1).
/// Позволяет системе не зависеть от конкретного почтового сервера (Exchange/Outlook/эмулятор).
/// </summary>
public interface IMailSource
{
    /// <summary>
    /// Асинхронно читает входящие письма как поток.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены для прерывания чтения.</param>
    /// <returns>Поток входящих писем <see cref="EmailReceived"/>.</returns>
    IAsyncEnumerable<EmailReceived> ReadAsync(CancellationToken cancellationToken);
}
