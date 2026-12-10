using Microsoft.Extensions.DependencyInjection;
using Quartz;
using Reporting.Worker.Services;

namespace Reporting.Worker.Jobs;

/// <summary>
/// Задача Quartz.NET ежедневного дайджеста (ТЗ §3.3.2). Тонкая обёртка над
/// <see cref="IDigestService"/>: логика формирования и логирование результата выполняются
/// в сервисе, поскольку он же вызывается по команде <c>DigestTriggerRequested</c> из API.
/// </summary>
/// <param name="scopeFactory">
/// Фабрика областей видимости DI: <see cref="IDigestService"/> и контекст БД зарегистрированы
/// как scoped, а экземпляр Job живёт дольше одной области.
/// </param>
[DisallowConcurrentExecution]
public class DigestJob(IServiceScopeFactory scopeFactory) : IJob
{
    /// <inheritdoc />
    public async Task Execute(IJobExecutionContext context)
    {
        await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
        IDigestService digestService = scope.ServiceProvider.GetRequiredService<IDigestService>();

        await digestService.RunAsync(context.CancellationToken);
    }
}
