using Procurement.Api.Contracts;
using Procurement.Api.Services;

namespace Procurement.Api.Tests;

/// <summary>
/// Фейковый клиент DLQ для интеграционных тестов: не обращается к RabbitMQ Management API,
/// а отдаёт заранее заданные сообщения и имитирует возврат сообщения в обработку.
/// </summary>
public sealed class FakeDlqClient : IDlqClient
{
    /// <summary>Суффикс DLQ-очередей, используемый в тестовых данных.</summary>
    private const string QueueSuffix = "_error";

    /// <summary>Сообщения DLQ, доступные тестам.</summary>
    private readonly List<DlqMessageDto> _messages = [];

    /// <summary>
    /// Добавляет сообщение в тестовую DLQ.
    /// </summary>
    /// <param name="message">Сообщение DLQ.</param>
    public void Add(DlqMessageDto message) => _messages.Add(message);

    /// <inheritdoc />
    public Task<IReadOnlyList<DlqMessageDto>> GetMessagesAsync(
        string? queueName,
        DateTime? from,
        DateTime? to,
        CancellationToken cancellationToken)
    {
        IEnumerable<DlqMessageDto> query = _messages;

        if (!string.IsNullOrWhiteSpace(queueName))
        {
            string filter = queueName.Trim();
            string filterWithSuffix = filter.EndsWith(QueueSuffix, StringComparison.OrdinalIgnoreCase)
                ? filter
                : filter + QueueSuffix;

            query = query.Where(message =>
                string.Equals(message.QueueName, filter, StringComparison.OrdinalIgnoreCase)
                || string.Equals(message.QueueName, filterWithSuffix, StringComparison.OrdinalIgnoreCase));
        }

        if (from.HasValue)
            query = query.Where(message => message.SentTime >= from);

        if (to.HasValue)
            query = query.Where(message => message.SentTime <= to);

        IReadOnlyList<DlqMessageDto> result = query
            .OrderBy(message => message.SentTime ?? DateTime.MinValue)
            .ThenBy(message => message.MessageId, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return Task.FromResult(result);
    }

    /// <inheritdoc />
    public Task<DlqRequeueResponse?> RequeueAsync(string messageId, CancellationToken cancellationToken)
    {
        DlqMessageDto? message = _messages.FirstOrDefault(item =>
            string.Equals(item.MessageId, messageId, StringComparison.OrdinalIgnoreCase));

        if (message is null)
            return Task.FromResult<DlqRequeueResponse?>(null);

        return Task.FromResult<DlqRequeueResponse?>(new DlqRequeueResponse
        {
            MessageId = message.MessageId,
            SourceQueue = message.QueueName,
            TargetExchange = "Procurement.Shared.Messages:EmailReceived",
            RequeuedAt = DateTime.UtcNow
        });
    }
}
