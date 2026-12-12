using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Procurement.Api.Configuration;
using Procurement.Api.Contracts;
using Procurement.Shared.Configuration;

namespace Procurement.Api.Services;

/// <summary>
/// Реализация <see cref="IDlqClient"/> поверх RabbitMQ Management HTTP API.
/// Сообщения читаются методом <c>/api/queues/{vhost}/{queue}/get</c>, а возврат выполняется
/// публикацией исходного конверта MassTransit в exchange очереди-обработчика
/// (<c>/api/exchanges/{vhost}/{exchange}/publish</c>), ТЗ §4.2, §10.
/// </summary>
/// <param name="httpClientFactory">Фабрика HTTP-клиентов.</param>
/// <param name="dlqOptions">Настройки доступа к Management API.</param>
/// <param name="rabbitOptions">Настройки подключения к RabbitMQ (учётные данные, хост).</param>
/// <param name="timeProvider">
/// Поставщик текущего времени (UTC). В приложении — <see cref="TimeProvider.System"/>,
/// в тестах — <c>FakeTimeProvider</c>.
/// </param>
/// <param name="logger">Логгер.</param>
public sealed class RabbitMqManagementClient(
    IHttpClientFactory httpClientFactory,
    IOptions<DlqSettings> dlqOptions,
    IOptions<RabbitMqSettings> rabbitOptions,
    TimeProvider timeProvider,
    ILogger<RabbitMqManagementClient> logger) : IDlqClient
{
    /// <summary>Кодировка тела сообщений при чтении из очереди.</summary>
    private const string PayloadEncoding = "auto";

    /// <summary>MIME-тип публикуемых сообщений.</summary>
    private const string JsonContentType = "application/json";

    /// <inheritdoc />
    public async Task<IReadOnlyList<DlqMessageDto>> GetMessagesAsync(
        string? queueName,
        DateTime? from,
        DateTime? to,
        CancellationToken cancellationToken)
    {
        using HttpClient client = CreateClient();
        IReadOnlyList<string> queues = await GetDlqQueueNamesAsync(client, queueName, cancellationToken);

        List<DlqMessageDto> messages = [];

        foreach (string queue in queues)
        {
            IReadOnlyList<RawMessage> rawMessages =
                await ReadMessagesAsync(client, queue, ackRequeue: true, cancellationToken);

            foreach (RawMessage rawMessage in rawMessages)
            {
                if (string.IsNullOrEmpty(rawMessage.Envelope.MessageId))
                    continue;

                if (from.HasValue && (rawMessage.Envelope.SentTime is null || rawMessage.Envelope.SentTime < from))
                    continue;

                if (to.HasValue && (rawMessage.Envelope.SentTime is null || rawMessage.Envelope.SentTime > to))
                    continue;

                messages.Add(new DlqMessageDto
                {
                    MessageId = rawMessage.Envelope.MessageId,
                    QueueName = queue,
                    MessageType = rawMessage.Envelope.MessageType,
                    Reason = rawMessage.Envelope.Reason,
                    SentTime = rawMessage.Envelope.SentTime,
                    DeliveryCount = rawMessage.Envelope.DeliveryCount,
                    Payload = rawMessage.Payload
                });
            }
        }

        return messages
            .OrderBy(message => message.SentTime ?? DateTime.MinValue)
            .ThenBy(message => message.MessageId, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <inheritdoc />
    public async Task<DlqRequeueResponse?> RequeueAsync(string messageId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(messageId))
            return null;

        using HttpClient client = CreateClient();
        IReadOnlyList<string> queues = await GetDlqQueueNamesAsync(client, queueName: null, cancellationToken);

        foreach (string queue in queues)
        {
            // Сообщения извлекаются из очереди (ack_requeue_false), чтобы найти нужное по messageId.
            // Все остальные сообщения возвращаются в исходную DLQ-очередь, чтобы не терять их.
            IReadOnlyList<RawMessage> messages =
                await ReadMessagesAsync(client, queue, ackRequeue: false, cancellationToken);

            if (messages.Count == 0)
                continue;

            RawMessage? target = messages.FirstOrDefault(message =>
                string.Equals(message.Envelope.MessageId, messageId, StringComparison.OrdinalIgnoreCase));

            if (target is null)
            {
                foreach (RawMessage message in messages)
                    await PublishAsync(client, exchange: string.Empty, routingKey: queue, message.Payload, cancellationToken);

                continue;
            }

            foreach (RawMessage message in messages.Where(message => !ReferenceEquals(message, target)))
                await PublishAsync(client, exchange: string.Empty, routingKey: queue, message.Payload, cancellationToken);

            string originalQueue = RemoveQueueSuffix(queue);
            string targetExchange = await ResolveTargetExchangeAsync(client, originalQueue, cancellationToken);

            if (string.IsNullOrWhiteSpace(targetExchange))
            {
                logger.LogWarning(
                    "Для DLQ-очереди {QueueName} не найдено привязанного exchange. Сообщение {MessageId} возвращается в очередь {OriginalQueue}.",
                    queue, messageId, originalQueue);

                await PublishAsync(client, exchange: string.Empty, routingKey: originalQueue, target.Payload, cancellationToken);
            }
            else
            {
                await PublishAsync(client, targetExchange, routingKey: string.Empty, target.Payload, cancellationToken);
            }

            logger.LogInformation(
                "Сообщение {MessageId} возвращено из DLQ-очереди {QueueName} в обработку через exchange {Exchange}.",
                messageId, queue, string.IsNullOrWhiteSpace(targetExchange) ? "(default)" : targetExchange);

            return new DlqRequeueResponse
            {
                MessageId = target.Envelope.MessageId,
                SourceQueue = queue,
                TargetExchange = string.IsNullOrWhiteSpace(targetExchange) ? originalQueue : targetExchange,
                RequeuedAt = timeProvider.GetUtcNow().UtcDateTime
            };
        }

        return null;
    }

    /// <summary>
    /// Создаёт HTTP-клиент Management API с базовым адресом, таймаутом и Basic-аутентификацией.
    /// </summary>
    /// <returns>Готовый к использованию HTTP-клиент.</returns>
    private HttpClient CreateClient()
    {
        DlqSettings settings = dlqOptions.Value;
        RabbitMqSettings rabbit = rabbitOptions.Value;

        if (string.IsNullOrWhiteSpace(rabbit.Host))
            throw new InvalidOperationException(
                "Не задан хост RabbitMQ ('RabbitMq:Host'): просмотр DLQ недоступен в режиме in-memory транспорта.");

        HttpClient client = httpClientFactory.CreateClient();
        client.BaseAddress = new Uri(BuildBaseUrl(settings, rabbit.Host));
        client.Timeout = TimeSpan.FromSeconds(settings.TimeoutSeconds > 0 ? settings.TimeoutSeconds : 10);

        string credentials = Convert.ToBase64String(
            Encoding.UTF8.GetBytes($"{rabbit.Username}:{rabbit.Password}"));

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", credentials);

        return client;
    }

    /// <summary>
    /// Строит базовый адрес Management API: из настройки либо из хоста брокера и порта.
    /// </summary>
    /// <param name="settings">Настройки DLQ.</param>
    /// <param name="rabbitHost">Хост RabbitMQ.</param>
    /// <returns>Базовый адрес вида <c>http://host:15672</c>.</returns>
    private static string BuildBaseUrl(DlqSettings settings, string rabbitHost)
    {
        if (!string.IsNullOrWhiteSpace(settings.ManagementApiBaseUrl))
            return settings.ManagementApiBaseUrl.TrimEnd('/');

        int port = settings.ManagementPort > 0 ? settings.ManagementPort : 15672;

        return $"http://{rabbitHost.Trim()}:{port}";
    }

    /// <summary>
    /// Возвращает имена DLQ-очередей: все очереди с суффиксом <c>_error</c> либо указанную очередь.
    /// </summary>
    /// <param name="client">HTTP-клиент Management API.</param>
    /// <param name="queueName">Фильтр по имени очереди (может быть без суффикса).</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Имена DLQ-очередей.</returns>
    private async Task<IReadOnlyList<string>> GetDlqQueueNamesAsync(
        HttpClient client,
        string? queueName,
        CancellationToken cancellationToken)
    {
        string queueSuffix = GetQueueSuffix();
        string url = $"/api/queues/{EncodeVhost()}";

        List<QueueInfo>? queues = await client.GetFromJsonAsync<List<QueueInfo>>(url, cancellationToken) ?? [];

        IEnumerable<QueueInfo> dlqQueues = queues
            .Where(queue => queue.Name.EndsWith(queueSuffix, StringComparison.OrdinalIgnoreCase));

        if (!string.IsNullOrWhiteSpace(queueName))
        {
            string filter = queueName.Trim();
            string filterWithSuffix = filter.EndsWith(queueSuffix, StringComparison.OrdinalIgnoreCase)
                ? filter
                : filter + queueSuffix;

            dlqQueues = dlqQueues.Where(queue =>
                string.Equals(queue.Name, filter, StringComparison.OrdinalIgnoreCase)
                || string.Equals(queue.Name, filterWithSuffix, StringComparison.OrdinalIgnoreCase));
        }

        return dlqQueues
            .Select(queue => queue.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Читает сообщения из указанной очереди через Management API.
    /// </summary>
    /// <param name="client">HTTP-клиент Management API.</param>
    /// <param name="queue">Имя очереди.</param>
    /// <param name="ackRequeue">
    /// <c>true</c> — сообщения остаются в очереди (<c>ack_requeue_true</c>);
    /// <c>false</c> — сообщения извлекаются из очереди (<c>ack_requeue_false</c>).
    /// </param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Прочитанные сообщения с разобранными конвертами.</returns>
    private async Task<IReadOnlyList<RawMessage>> ReadMessagesAsync(
        HttpClient client,
        string queue,
        bool ackRequeue,
        CancellationToken cancellationToken)
    {
        int count = dlqOptions.Value.MessageCount > 0 ? dlqOptions.Value.MessageCount : 100;

        var request = new
        {
            count,
            ackmode = ackRequeue ? "ack_requeue_true" : "ack_requeue_false",
            encoding = PayloadEncoding,
            truncate = 50000
        };

        string url = $"/api/queues/{EncodeVhost()}/{Uri.EscapeDataString(queue)}/get";

        using HttpResponseMessage response = await client.PostAsJsonAsync(url, request, cancellationToken);
        await EnsureSuccessAsync(response, $"чтение сообщений очереди '{queue}'", cancellationToken);

        List<QueueMessage>? payloads = await response.Content.ReadFromJsonAsync<List<QueueMessage>>(cancellationToken)
                                        ?? [];

        List<RawMessage> messages = [];

        foreach (QueueMessage payload in payloads)
        {
            if (string.IsNullOrWhiteSpace(payload.Payload))
                continue;

            messages.Add(new RawMessage(payload.Payload, ParseEnvelope(payload.Payload)));
        }

        return messages;
    }

    /// <summary>
    /// Разбирает JSON-конверт MassTransit: идентификатор, тип, время отправки и причину ошибки.
    /// </summary>
    /// <param name="payload">Исходный JSON сообщения.</param>
    /// <returns>Метаданные конверта.</returns>
    private static EnvelopeMetadata ParseEnvelope(string payload)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(payload);
            JsonElement root = document.RootElement;

            string messageId = TryGetString(root, "messageId") ?? string.Empty;
            string? messageType = TryGetFirstMessageType(root);
            DateTime? sentTime = TryGetDateTime(root, "sentTime");
            int? deliveryCount = TryGetInt(root, "deliveryCount");
            string? reason = TryGetFaultReason(root);

            return new EnvelopeMetadata(messageId, messageType, sentTime, deliveryCount, reason);
        }
        catch (JsonException)
        {
            return new EnvelopeMetadata(string.Empty, null, null, null, null);
        }
    }

    /// <summary>
    /// Возвращает первый тип сообщения из массива <c>messageType</c> конверта.
    /// </summary>
    /// <param name="root">Корневой элемент JSON-конверта.</param>
    /// <returns>URN типа сообщения либо <c>null</c>.</returns>
    private static string? TryGetFirstMessageType(JsonElement root)
    {
        if (!root.TryGetProperty("messageType", out JsonElement messageType)
            || messageType.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        return messageType.EnumerateArray()
            .Where(item => item.ValueKind == JsonValueKind.String)
            .Select(item => item.GetString())
            .FirstOrDefault();
    }

    /// <summary>
    /// Извлекает причину ошибки из заголовков конверта (<c>MT-Fault-Message</c>).
    /// </summary>
    /// <param name="root">Корневой элемент JSON-конверта.</param>
    /// <returns>Текст причины либо <c>null</c>.</returns>
    private static string? TryGetFaultReason(JsonElement root)
    {
        if (!root.TryGetProperty("headers", out JsonElement headers)
            || headers.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        return TryGetString(headers, "MT-Fault-Message");
    }

    /// <summary>
    /// Возвращает строковое свойство JSON-объекта.
    /// </summary>
    /// <param name="element">JSON-объект.</param>
    /// <param name="propertyName">Имя свойства.</param>
    /// <returns>Значение либо <c>null</c>.</returns>
    private static string? TryGetString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out JsonElement property)
        && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;

    /// <summary>
    /// Возвращает целочисленное свойство JSON-объекта.
    /// </summary>
    /// <param name="element">JSON-объект.</param>
    /// <param name="propertyName">Имя свойства.</param>
    /// <returns>Значение либо <c>null</c>.</returns>
    private static int? TryGetInt(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out JsonElement property)
        && property.TryGetInt32(out int value)
            ? value
            : null;

    /// <summary>
    /// Возвращает дату и время из JSON-свойства (ISO 8601, в том числе с суффиксом <c>Z</c>).
    /// </summary>
    /// <param name="element">JSON-объект.</param>
    /// <param name="propertyName">Имя свойства.</param>
    /// <returns>Время в UTC либо <c>null</c>.</returns>
    private static DateTime? TryGetDateTime(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out JsonElement property)
            || property.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        string? value = property.GetString();

        if (DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset parsed))
            return parsed.UtcDateTime;

        return null;
    }

    /// <summary>
    /// Находит exchange, в который привязана исходная (не-DLQ) очередь обработчика.
    /// </summary>
    /// <param name="client">HTTP-клиент Management API.</param>
    /// <param name="originalQueue">Имя очереди обработчика без суффикса DLQ.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Имя exchange либо пустая строка, если привязка не найдена.</returns>
    private async Task<string> ResolveTargetExchangeAsync(
        HttpClient client,
        string originalQueue,
        CancellationToken cancellationToken)
    {
        string url = $"/api/queues/{EncodeVhost()}/{Uri.EscapeDataString(originalQueue)}/bindings";

        try
        {
            List<BindingInfo>? bindings = await client.GetFromJsonAsync<List<BindingInfo>>(url, cancellationToken);

            return bindings?
                .Where(binding => !string.IsNullOrWhiteSpace(binding.Source)
                                  && string.Equals(binding.Destination, originalQueue, StringComparison.OrdinalIgnoreCase))
                .Select(binding => binding.Source)
                .FirstOrDefault() ?? string.Empty;
        }
        catch (HttpRequestException exception)
        {
            logger.LogWarning(
                exception,
                "Не удалось получить привязки очереди {QueueName} для возврата сообщения из DLQ.",
                originalQueue);

            return string.Empty;
        }
    }

    /// <summary>
    /// Публикует сообщение в указанный exchange (или в default exchange по имени очереди).
    /// </summary>
    /// <param name="client">HTTP-клиент Management API.</param>
    /// <param name="exchange">Имя exchange; пустая строка — default exchange (<c>amq.default</c>).</param>
    /// <param name="routingKey">Ключ маршрутизации (для default exchange — имя очереди).</param>
    /// <param name="payload">Исходный JSON-конверт сообщения.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    private async Task PublishAsync(
        HttpClient client,
        string exchange,
        string routingKey,
        string payload,
        CancellationToken cancellationToken)
    {
        string exchangeName = string.IsNullOrWhiteSpace(exchange) ? "amq.default" : exchange;

        var request = new
        {
            properties = new
            {
                delivery_mode = 2,
                content_type = JsonContentType
            },
            routing_key = routingKey,
            payload,
            payload_encoding = "string"
        };

        string url = $"/api/exchanges/{EncodeVhost()}/{Uri.EscapeDataString(exchangeName)}/publish";

        using HttpResponseMessage response = await client.PostAsJsonAsync(url, request, cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    /// <summary>
    /// Проверяет успешность ответа Management API и формирует понятную ошибку.
    /// </summary>
    /// <param name="response">HTTP-ответ.</param>
    /// <param name="operation">Описание операции для сообщения об ошибке.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    private static async Task EnsureSuccessAsync(
        HttpResponseMessage response,
        string operation,
        CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
            return;

        string body = await response.Content.ReadAsStringAsync(cancellationToken);

        throw new HttpRequestException(
            $"RabbitMQ Management API: ошибка при выполнении операции «{operation}» ({(int)response.StatusCode}): {body}");
    }

    /// <summary>
    /// Возвращает закодированный виртуальный хост для URL.
    /// </summary>
    /// <returns>Значение <c>%2F</c> для «/» либо URL-кодированное имя.</returns>
    private string EncodeVhost() => Uri.EscapeDataString(GetVhost());

    /// <summary>
    /// Возвращает виртуальный хост из настроек (по умолчанию «/»).
    /// </summary>
    /// <returns>Имя виртуального хоста.</returns>
    private string GetVhost()
    {
        string vhost = dlqOptions.Value.VirtualHost;

        return string.IsNullOrWhiteSpace(vhost) ? "/" : vhost.Trim();
    }

    /// <summary>
    /// Возвращает суффикс DLQ-очередей из настроек.
    /// </summary>
    /// <returns>Суффикс (по умолчанию <c>_error</c>).</returns>
    private string GetQueueSuffix()
    {
        string suffix = dlqOptions.Value.QueueSuffix;

        return string.IsNullOrWhiteSpace(suffix) ? "_error" : suffix.Trim();
    }

    /// <summary>
    /// Отрезает суффикс DLQ от имени очереди, чтобы получить имя очереди обработчика.
    /// </summary>
    /// <param name="queueName">Имя DLQ-очереди.</param>
    /// <returns>Имя очереди обработчика.</returns>
    private string RemoveQueueSuffix(string queueName)
    {
        string suffix = GetQueueSuffix();

        return queueName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
            ? queueName[..^suffix.Length]
            : queueName;
    }

    /// <summary>
    /// Описание очереди RabbitMQ из Management API.
    /// </summary>
    /// <param name="Name">Имя очереди.</param>
    private sealed record QueueInfo(string Name);

    /// <summary>
    /// Сообщение, полученное из очереди через Management API.
    /// </summary>
    /// <param name="Payload">Тело сообщения.</param>
    private sealed record QueueMessage(string Payload);

    /// <summary>
    /// Привязка очереди к exchange из Management API.
    /// </summary>
    /// <param name="Source">Имя exchange-источника.</param>
    /// <param name="Destination">Имя очереди-назначения.</param>
    private sealed record BindingInfo(string Source, string Destination);

    /// <summary>
    /// Прочитанное сообщение с разобранными метаданными конверта.
    /// </summary>
    /// <param name="Payload">Исходный JSON.</param>
    /// <param name="Envelope">Метаданные конверта.</param>
    private sealed record RawMessage(string Payload, EnvelopeMetadata Envelope);

    /// <summary>
    /// Метаданные конверта MassTransit.
    /// </summary>
    /// <param name="MessageId">Идентификатор сообщения.</param>
    /// <param name="MessageType">Тип сообщения.</param>
    /// <param name="SentTime">Время отправки (UTC).</param>
    /// <param name="DeliveryCount">Количество доставок.</param>
    /// <param name="Reason">Причина попадания в DLQ.</param>
    private sealed record EnvelopeMetadata(
        string MessageId,
        string? MessageType,
        DateTime? SentTime,
        int? DeliveryCount,
        string? Reason);
}







