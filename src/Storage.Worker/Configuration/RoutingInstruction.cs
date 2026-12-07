namespace Storage.Worker.Configuration;

/// <summary>
/// Одна инструкция маршрутизации письма (ТЗ §3.2.4): конфигурируемое правило «условие → действие».
/// Позволяет перемещать письмо в заданную папку и игнорировать его при обработке как закупки
/// (например, <c>КИМ</c>, <c>[АРХИВ]</c>, <c>[СПАМ]</c>).
/// </summary>
public class RoutingInstruction
{
    /// <summary>
    /// Человекопонятное имя инструкции (например, <c>КИМ</c>, <c>Архив</c>).
    /// Используется только для логирования.
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Поле письма, в котором выполняется поиск <see cref="MatchText"/>:
    /// <c>Subject</c> — только тема, <c>Body</c> — только тело, <c>Both</c> — тема или тело.
    /// Сравнение выполняется без учёта регистра.
    /// </summary>
    public string MatchField { get; set; } = string.Empty;

    /// <summary>
    /// Текст (литерал), наличие которого в выбранном поле означает совпадение инструкции.
    /// </summary>
    public string MatchText { get; set; } = string.Empty;

    /// <summary>
    /// Действие над письмом при совпадении условия (в текущей реализации — <c>MoveToFolder</c>).
    /// </summary>
    public string Action { get; set; } = string.Empty;

    /// <summary>
    /// Имя целевой папки, в которую перемещается письмо при совпадении условия.
    /// </summary>
    public string Folder { get; set; } = string.Empty;
}
