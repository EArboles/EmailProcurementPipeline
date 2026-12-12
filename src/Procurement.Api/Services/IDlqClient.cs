using Procurement.Api.Contracts;

namespace Procurement.Api.Services;

/// <summary>
/// Клиент RabbitMQ Management API: просмотр Dead Letter Queue (DLQ) и возврат сообщений
/// в обработку (ТЗ §4.2, §10). Абстракция позволяет подменить реальный брокер в интеграционных тестах.
/// </summary>
public interface IDlqClient
{
    /// <summary>
    /// Возвращает сообщения из DLQ-очередей с необязательными фильтрами.
    /// </summary>
    /// <param name="queueName">
    /// Имя DLQ-очереди либо базовое имя очереди обработчика (без суффикса <c>_error</c>).
    /// </param>
    /// <param name="from">Нижняя граница времени отправки сообщения (включительно, UTC).</param>
    /// <param name="to">Верхняя граница времени отправки сообщения (включительно, UTC).</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Отсортированный по времени отправки список сообщений DLQ.</returns>
    Task<IReadOnlyList<DlqMessageDto>> GetMessagesAsync(
        string? queueName,
        DateTime? from,
        DateTime? to,
        CancellationToken cancellationToken);

    /// <summary>
    /// Возвращает сообщение с указанным идентификатором из DLQ обратно в обработку.
    /// </summary>
    /// <param name="messageId">Идентификатор сообщения (поле <c>messageId</c> конверта MassTransit).</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Результат возврата либо <c>null</c>, если сообщение в DLQ не найдено.</returns>
    Task<DlqRequeueResponse?> RequeueAsync(string messageId, CancellationToken cancellationToken);
}
