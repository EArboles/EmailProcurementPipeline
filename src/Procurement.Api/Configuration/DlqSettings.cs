namespace Procurement.Api.Configuration;

/// <summary>
/// Настройки доступа к RabbitMQ Management API: используются для просмотра Dead Letter Queue (DLQ)
/// и возврата сообщений в обработку (ТЗ §4.2, §10).
/// </summary>
public sealed class DlqSettings
{
    /// <summary>
    /// Базовый адрес RabbitMQ Management API. Если значение пустое, адрес строится
    /// из <c>RabbitMq:Host</c> и <see cref="ManagementPort"/>
    /// (например, <c>http://localhost:15672</c>).
    /// </summary>
    public string ManagementApiBaseUrl { get; set; } = string.Empty;

    /// <summary>
    /// Порт RabbitMQ Management API. По умолчанию — 15672.
    /// </summary>
    public int ManagementPort { get; set; } = 15672;

    /// <summary>
    /// Виртуальный хост RabbitMQ. По умолчанию — «/» (в URL кодируется как <c>%2F</c>).
    /// </summary>
    public string VirtualHost { get; set; } = "/";

    /// <summary>
    /// Максимальное количество сообщений, читаемых из одной DLQ-очереди за один запрос.
    /// </summary>
    public int MessageCount { get; set; } = 100;

    /// <summary>
    /// Таймаут HTTP-запросов к RabbitMQ Management API в секундах.
    /// </summary>
    public int TimeoutSeconds { get; set; } = 10;

    /// <summary>
    /// Суффикс имени очереди DLQ, который добавляет MassTransit (по умолчанию <c>_error</c>).
    /// </summary>
    public string QueueSuffix { get; set; } = "_error";
}
