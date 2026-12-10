using MassTransit;
using Microsoft.Extensions.DependencyInjection;
using Procurement.Shared.Messages;
using Reporting.Worker.Services;

namespace Reporting.Worker.Consumers;

/// <summary>
/// Обработчик команды <see cref="DigestTriggerRequested"/> — ручной запуск дайджеста (ТЗ §10).
/// Вызывает <see cref="IDigestService"/>, полученный из отдельной области видимости DI,
/// чтобы не зависеть от времени жизни, назначенного консьюмеру транспортом.
/// Логирует только инициатора: факт формирования дайджеста логирует сам сервис.
/// </summary>
/// <param name="scopeFactory">Фабрика областей видимости DI.</param>
/// <param name="logger">Логгер.</param>
public class DigestTriggerRequestedConsumer(
    IServiceScopeFactory scopeFactory,
    ILogger<DigestTriggerRequestedConsumer> logger) : IConsumer<DigestTriggerRequested>
{
    /// <inheritdoc />
    public async Task Consume(ConsumeContext<DigestTriggerRequested> context)
    {
        DigestTriggerRequested message = context.Message;

        using IDisposable logScope = Serilog.Context.LogContext.PushProperty("CorrelationId", message.CorrelationId);

        logger.LogInformation(
            "Ручной запуск дайджеста (Инициатор: {RequestedBy}).",
            message.RequestedBy ?? "не указан");

        await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
        IDigestService digestService = scope.ServiceProvider.GetRequiredService<IDigestService>();

        await digestService.RunAsync(context.CancellationToken);
    }
}
