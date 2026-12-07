namespace Storage.Worker.Data.Entities;

/// <summary>
/// Статус обработки входящего письма (ТЗ §8, столбец <c>status</c>).
/// </summary>
public enum EmailStatus
{
    /// <summary>
    /// Письмо получено и ожидает обработки.
    /// </summary>
    Received = 0,

    /// <summary>
    /// Письмо успешно обработано.
    /// </summary>
    Processed = 1,

    /// <summary>
    /// Обработка письма завершилась ошибкой (например, закупка не найдена, срок истёк).
    /// </summary>
    Failed = 2,

    /// <summary>
    /// Письмо проигнорировано (например, автоответ робота, ТЗ §3.1.3).
    /// </summary>
    Ignored = 3
}
