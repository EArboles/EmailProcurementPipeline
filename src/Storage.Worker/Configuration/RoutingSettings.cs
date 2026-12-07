namespace Storage.Worker.Configuration;

/// <summary>
/// Настройки инструкций маршрутизации письма (ТЗ §3.2.4).
/// Содержимое секции <c>"RoutingInstructions"</c> конфигурации: конфигурируемый список правил
/// «условие → действие», позволяющий маршрутизировать и игнорировать письма без изменения кода.
/// </summary>
public class RoutingSettings
{
    /// <summary>
    /// Список инструкций маршрутизации. Проверяются по порядку; первая совпавшая инструкция применяется.
    /// </summary>
    public List<RoutingInstruction> Instructions { get; set; } = [];
}
