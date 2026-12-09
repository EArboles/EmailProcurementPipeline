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
}
