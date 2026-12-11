using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Quartz;
using Reporting.Worker.Configuration;
using Reporting.Worker.Jobs;

namespace Reporting.Worker.Tests;

/// <summary>
/// Вспомогательный код для запуска <see cref="ProcurementReportJob"/> в тестах:
/// создание контекста выполнения Quartz и экземпляра задачи с тестовыми настройками.
/// </summary>
internal static class ReportJobTestHarness
{
    /// <summary>
    /// Создаёт мок контекста выполнения Quartz с неотменяемым токеном.
    /// </summary>
    /// <returns>Контекст выполнения задачи.</returns>
    public static IJobExecutionContext CreateJobContext()
    {
        Mock<IJobExecutionContext> contextMock = new();
        contextMock.SetupGet(context => context.CancellationToken).Returns(CancellationToken.None);

        return contextMock.Object;
    }

    /// <summary>
    /// Создаёт задачу формирования отчётов с заданным корневым путём хранилища.
    /// </summary>
    /// <param name="scopeFactory">Фабрика областей видимости DI (контекст БД создаётся внутри задачи).</param>
    /// <param name="rootPath">Корневой путь файлового хранилища, куда сохраняются отчёты.</param>
    /// <param name="timeProvider">
    /// Поставщик времени; по умолчанию — <see cref="TimeProvider.System"/>.
    /// В тестах передаётся <c>FakeTimeProvider</c>, чтобы сдвигать время вперёд.
    /// </param>
    /// <returns>Экземпляр <see cref="ProcurementReportJob"/>.</returns>
    public static ProcurementReportJob CreateJob(
        IServiceScopeFactory scopeFactory,
        string rootPath,
        TimeProvider? timeProvider = null) =>
        new(
            scopeFactory,
            Options.Create(new ReportingSettings { RootPath = rootPath }),
            timeProvider ?? TimeProvider.System,
            NullLogger<ProcurementReportJob>.Instance);
}
