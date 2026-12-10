namespace Reporting.Worker.Configuration;

/// <summary>
/// Настройки ежедневного дайджеста (секция <c>Reporting:Digest</c>, ТЗ §3.3.2, §3.3.3).
/// </summary>
public class DigestSettings
{
    /// <summary>
    /// Cron-выражение Quartz.NET для запуска <c>DigestJob</c>.
    /// По умолчанию — ежедневно в 18:30 (6 полей: секунды минуты часы день месяц день-недели).
    /// </summary>
    public string Schedule { get; set; } = "0 30 18 * * ?";

    /// <summary>
    /// Окно агрегации в часах: в дайджест попадают закупки, завершённые за последние N часов.
    /// </summary>
    public int WindowHours { get; set; } = 24;

    /// <summary>
    /// Получатели сводного письма (ТЗ §3.3.3).
    /// Заполните Recipients для production (например, ["ivanov@home-domain.local"]).
    /// Пустой массив — только для dev: письмо отправить некому, но PDF-дайджест всё равно создаётся.
    /// </summary>
    public List<string> Recipients { get; set; } = [];
}
