using Reporting.Worker.Configuration;

namespace Reporting.Worker.Tests.Configuration;

/// <summary>
/// Юнит-тесты <see cref="ReportingSettings"/>: проверяют значения по умолчанию, от которых зависит
/// планировщик формирования отчётов и путь сохранения PDF (ТЗ §3.3.1).
/// </summary>
public sealed class ReportingSettingsTests
{
    /// <summary>
    /// Интервал опроса БД по умолчанию должен быть равен одной минуте (тестовый режим).
    /// </summary>
    [Fact]
    public void ReportingSettings_CheckIntervalMinutes_DefaultsToOneMinute()
    {
        ReportingSettings settings = new();

        Assert.Equal(1, settings.CheckIntervalMinutes);
    }

    /// <summary>
    /// Корневой путь хранилища по умолчанию должен быть пустой строкой, а не <c>null</c>:
    /// иначе комбинация <c>Path.Combine</c> в генераторе отчёта даст неожиданный путь.
    /// </summary>
    [Fact]
    public void ReportingSettings_RootPath_DefaultsToEmptyString()
    {
        ReportingSettings settings = new();

        Assert.Equal(string.Empty, settings.RootPath);
    }

    /// <summary>
    /// Настройки дайджеста инициализированы по умолчанию: расписание 18:30, окно 24 часа,
    /// пустой список получателей (заполняется в production-конфигурации, ТЗ §3.3.2, §3.3.3).
    /// </summary>
    [Fact]
    public void ReportingSettings_Digest_DefaultsToDailyScheduleAndTwentyFourHourWindow()
    {
        ReportingSettings settings = new();

        Assert.NotNull(settings.Digest);
        Assert.Equal("0 30 18 * * ?", settings.Digest.Schedule);
        Assert.Equal(24, settings.Digest.WindowHours);
        Assert.Empty(settings.Digest.Recipients);
    }

    /// <summary>
    /// Значения по умолчанию <see cref="DigestSettings"/> совпадают со значениями,
    /// которые ожидает планировщик Quartz.NET и сервис формирования дайджеста.
    /// </summary>
    [Fact]
    public void DigestSettings_NewInstance_HasDailyScheduleAndEmptyRecipients()
    {
        DigestSettings settings = new();

        Assert.Equal("0 30 18 * * ?", settings.Schedule);
        Assert.Equal(24, settings.WindowHours);
        Assert.Empty(settings.Recipients);
    }
}
