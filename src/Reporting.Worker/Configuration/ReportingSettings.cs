namespace Reporting.Worker.Configuration;

/// <summary>
/// Настройки Reporting.Worker (секция "Reporting" в конфигурации).
/// </summary>
public class ReportingSettings
{
    /// <summary>
    /// Базовый (корневой) путь к файловому хранилищу закупок.
    /// Отчёт сохраняется в <c>{RootPath}/{Год}/{Номер}/report.pdf</c> (ТЗ §3.3.1).
    /// </summary>
    public string RootPath { get; set; } = string.Empty;

    /// <summary>
    /// Интервал опроса БД планировщиком Quartz.NET на предмет закупок с истёкшим сроком подачи заявок
    /// (в минутах). Для тестового режима достаточно 1 минуты.
    /// </summary>
    public int CheckIntervalMinutes { get; set; } = 1;

    /// <summary>
    /// Настройки ежедневного дайджеста: расписание, окно агрегации и получатели
    /// (ТЗ §3.3.2, §3.3.3).
    /// </summary>
    public DigestSettings Digest { get; set; } = new();
}
