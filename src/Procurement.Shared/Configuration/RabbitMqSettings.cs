namespace Procurement.Shared.Configuration;

/// <summary>
/// Настройки подключения к RabbitMQ.
/// </summary>
public class RabbitMqSettings
{
    /// <summary>
    /// Хост брокера.
    /// </summary>
    public string Host { get; set; } = string.Empty;

    /// <summary>
    /// Имя пользователя.
    /// </summary>
    public string Username { get; set; } = string.Empty;

    /// <summary>
    /// Пароль.
    /// </summary>
    public string Password { get; set; } = string.Empty;
}
