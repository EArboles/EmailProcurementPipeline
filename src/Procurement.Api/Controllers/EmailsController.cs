using MassTransit;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Procurement.Api.Contracts;
using Procurement.Data;
using Procurement.Data.Entities;
using Procurement.Shared.Messages;
using Procurement.Shared.Models;
using Swashbuckle.AspNetCore.Annotations;

namespace Procurement.Api.Controllers;

/// <summary>
/// Письма (ТЗ §10): приём JSON-письма в шину и просмотр писем с фильтрацией по статусу.
/// </summary>
/// <param name="dbContext">Контекст базы данных (чтение писем).</param>
/// <param name="publishEndpoint">Публикация события <see cref="EmailReceived"/> в шину.</param>
/// <param name="timeProvider">Поставщик текущего времени (UTC).</param>
[ApiController]
[Route("api/emails")]
[Tags("Emails")]
public sealed class EmailsController(
    ProcurementDbContext dbContext,
    IPublishEndpoint publishEndpoint,
    TimeProvider timeProvider) : ControllerBase
{
    /// <summary>
    /// Принимает письмо в формате JSON и публикует событие <see cref="EmailReceived"/> в шину.
    /// Обработку (сохранение в БД и файловое хранилище) выполняет <c>Storage.Worker</c> (ТЗ §5.1).
    /// </summary>
    /// <param name="request">Данные письма.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>202 Accepted с идентификатором принятого письма и корреляцией.</returns>
    [HttpPost]
    [SwaggerOperation(
        Summary = "Приём письма",
        Description = "Публикует событие EmailReceived в RabbitMQ. Сохранение письма выполняет Storage.Worker, поэтому ответ — 202 Accepted.")]
    [ProducesResponseType(typeof(EmailIngressResponse), StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<EmailIngressResponse>> Ingest(
        [FromBody] EmailIngressRequest request,
        CancellationToken cancellationToken)
    {
        DateTime now = timeProvider.GetUtcNow().UtcDateTime;
        Guid messageId = request.MessageId is null || request.MessageId == Guid.Empty
            ? Guid.NewGuid()
            : request.MessageId.Value;
        DateTime receivedAt = request.ReceivedAt ?? now;

        await publishEndpoint.Publish(new EmailReceived
        {
            MessageId = messageId,
            OccurredAt = now,
            CorrelationId = messageId.ToString(),
            From = request.From.Trim(),
            To = request.To ?? [],
            Cc = request.Cc ?? [],
            Bcc = request.Bcc ?? [],
            Subject = request.Subject,
            Body = request.Body,
            ReceivedAt = receivedAt,
            Headers = request.Headers ?? [],
            Attachments = [.. (request.Attachments ?? []).Select(attachment => new EmailAttachment
            {
                Name = attachment.Name,
                ContentType = string.IsNullOrWhiteSpace(attachment.ContentType)
                    ? "application/octet-stream"
                    : attachment.ContentType,
                SizeBytes = attachment.Content?.LongLength ?? 0,
                Content = attachment.Content ?? []
            })]
        }, cancellationToken);

        return Accepted(new EmailIngressResponse
        {
            MessageId = messageId,
            CorrelationId = messageId.ToString(),
            ReceivedAt = receivedAt
        });
    }

    /// <summary>
    /// Возвращает список писем с необязательной фильтрацией по статусу обработки.
    /// </summary>
    /// <param name="status">
    /// Статус письма: <c>Received</c>, <c>Processed</c>, <c>Failed</c> или <c>Ignored</c> (без учёта регистра).
    /// </param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Список писем, отсортированный по времени получения (сначала новые).</returns>
    [HttpGet]
    [SwaggerOperation(
        Summary = "Список писем",
        Description = "Возвращает письма с необязательной фильтрацией по статусу, например /api/emails?status=Failed.")]
    [ProducesResponseType(typeof(IReadOnlyList<EmailListItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IReadOnlyList<EmailListItemDto>>> GetEmails(
        [FromQuery] string? status,
        CancellationToken cancellationToken)
    {
        IQueryable<EmailEntity> query = dbContext.Emails.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!Enum.TryParse(status.Trim(), ignoreCase: true, out EmailStatus parsedStatus)
                || !Enum.IsDefined(parsedStatus))
            {
                return BadRequest(
                    $"Недопустимый статус письма '{status}'. Допустимые значения: {string.Join(", ", Enum.GetNames<EmailStatus>())}.");
            }

            query = query.Where(email => email.Status == parsedStatus);
        }

        // Проекция выполняется после материализации: Enum.ToString() в SQL-запросе не транслируется.
        var rows = await query
            .OrderByDescending(email => email.ReceivedAt)
            .Select(email => new
            {
                email.MessageId,
                email.FromAddress,
                email.Subject,
                email.Status,
                email.Classification,
                email.ReceivedAt,
                email.ProcessedAt
            })
            .ToListAsync(cancellationToken);

        List<EmailListItemDto> emails = [.. rows.Select(row => new EmailListItemDto
        {
            MessageId = row.MessageId,
            From = row.FromAddress,
            Subject = row.Subject,
            Status = row.Status.ToString(),
            Classification = row.Classification.ToString(),
            ReceivedAt = row.ReceivedAt,
            ProcessedAt = row.ProcessedAt
        })];

        return Ok(emails);
    }
}
