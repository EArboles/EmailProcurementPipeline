using Microsoft.AspNetCore.Mvc;
using Procurement.Api.Contracts;
using Procurement.Api.Services;
using Swashbuckle.AspNetCore.Annotations;

namespace Procurement.Api.Controllers;

/// <summary>
/// Dead Letter Queue (ТЗ §4.2, §10): просмотр сообщений DLQ и возврат их в обработку.
/// </summary>
/// <param name="dlqClient">Клиент RabbitMQ Management API.</param>
[ApiController]
[Route("api/dlq")]
[Tags("DLQ")]
public sealed class DlqController(IDlqClient dlqClient) : ControllerBase
{
    /// <summary>
    /// Возвращает сообщения из DLQ-очередей с необязательной фильтрацией.
    /// </summary>
    /// <param name="queueName">Имя DLQ-очереди либо базовое имя очереди обработчика (без суффикса <c>_error</c>).</param>
    /// <param name="from">Нижняя граница времени отправки сообщения (включительно, UTC).</param>
    /// <param name="to">Верхняя граница времени отправки сообщения (включительно, UTC).</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Список сообщений DLQ, отсортированный по времени отправки.</returns>
    [HttpGet]
    [SwaggerOperation(
        Summary = "Сообщения Dead Letter Queue",
        Description = "Возвращает сообщения из DLQ-очередей RabbitMQ с фильтрацией по очереди и времени отправки.")]
    [ProducesResponseType(typeof(IReadOnlyList<DlqMessageDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<DlqMessageDto>>> GetMessages(
        [FromQuery] string? queueName,
        [FromQuery] DateTime? from,
        [FromQuery] DateTime? to,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<DlqMessageDto> messages =
            await dlqClient.GetMessagesAsync(queueName, from, to, cancellationToken);

        return Ok(messages);
    }

    /// <summary>
    /// Возвращает сообщение из DLQ обратно в обработку через RabbitMQ Management API.
    /// </summary>
    /// <param name="messageId">Идентификатор сообщения (поле <c>messageId</c> конверта MassTransit).</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>202 Accepted с результатом возврата либо 404, если сообщение в DLQ не найдено.</returns>
    [HttpPost("{messageId}/requeue")]
    [SwaggerOperation(
        Summary = "Возврат сообщения из DLQ",
        Description = "Извлекает сообщение из DLQ и публикует его обратно в exchange очереди-обработчика для повторной обработки.")]
    [ProducesResponseType(typeof(DlqRequeueResponse), StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DlqRequeueResponse>> Requeue(
        string messageId,
        CancellationToken cancellationToken)
    {
        DlqRequeueResponse? result = await dlqClient.RequeueAsync(messageId, cancellationToken);

        if (result is null)
            return NotFound();

        return Accepted(result);
    }
}
