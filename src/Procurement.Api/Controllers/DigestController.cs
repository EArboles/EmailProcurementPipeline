using MassTransit;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Procurement.Api.Contracts;
using Procurement.Shared.Messages;
using Swashbuckle.AspNetCore.Annotations;

namespace Procurement.Api.Controllers;

/// <summary>
/// Дайджест (ТЗ §3.3.2, §10): ручной запуск формирования ежедневного дайджеста.
/// </summary>
/// <param name="publishEndpoint">Публикация команды <see cref="DigestTriggerRequested"/> в шину.</param>
/// <param name="timeProvider">
/// Поставщик текущего времени (UTC). В приложении — <see cref="TimeProvider.System"/>,
/// в тестах — <c>FakeTimeProvider</c>.
/// </param>
[ApiController]
[Route("api/digest")]
[Tags("Digest")]
public sealed class DigestController(IPublishEndpoint publishEndpoint, TimeProvider timeProvider) : ControllerBase
{
    /// <summary>
    /// Публикует команду ручного запуска дайджеста и возвращает 202 Accepted с идентификатором корреляции.
    /// </summary>
    /// <param name="request">
    /// Тело запроса с необязательной датой дайджеста; пустое тело допустимо.
    /// </param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>202 Accepted с идентификатором корреляции опубликованной команды.</returns>
    [HttpPost("trigger")]
    [SwaggerOperation(
        Summary = "Ручной запуск ежедневного дайджеста",
        Description = "Публикует команду в шину. Формирование дайджеста выполняет Reporting.Worker, поэтому ответ — 202 Accepted.")]
    [ProducesResponseType(typeof(DigestTriggerResponse), StatusCodes.Status202Accepted)]
    public async Task<ActionResult<DigestTriggerResponse>> Trigger(
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] DigestTriggerRequest? request,
        CancellationToken cancellationToken)
    {
        string correlationId = Guid.NewGuid().ToString();
        DateTime requestedAt = timeProvider.GetUtcNow().UtcDateTime;
        DateOnly? date = request?.Date;

        await publishEndpoint.Publish(new DigestTriggerRequested
        {
            RequestedAt = requestedAt,
            CorrelationId = correlationId,
            RequestedBy = "api",
            Date = date
        }, cancellationToken);

        return Accepted(new DigestTriggerResponse
        {
            CorrelationId = correlationId,
            RequestedAt = requestedAt,
            Date = date
        });
    }
}
