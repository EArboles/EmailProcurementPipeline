using System.Linq.Expressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Procurement.Api.Contracts;
using Procurement.Data;
using Procurement.Data.Entities;
using Swashbuckle.AspNetCore.Annotations;

namespace Procurement.Api.Controllers;

/// <summary>
/// Закупки (ТЗ §10): список с фильтрами, детали, вложения и метаданные отчёта.
/// </summary>
/// <param name="dbContext">Контекст базы данных.</param>
[ApiController]
[Route("api/procurements")]
[Tags("Procurements")]
public sealed class ProcurementsController(ProcurementDbContext dbContext) : ControllerBase
{
    /// <summary>
    /// Проекция закупки в элемент списка (используется в запросах списков).
    /// </summary>
    private static readonly Expression<Func<ProcurementEntity, ProcurementListItemDto>> ProcurementProjection =
        procurement => new ProcurementListItemDto
        {
            Id = procurement.Id,
            Number = procurement.Number,
            Type = procurement.Type,
            Responsible = procurement.Responsible,
            Deadline = procurement.Deadline,
            State = procurement.State,
            CreatedAt = procurement.CreatedAt,
            UpdatedAt = procurement.UpdatedAt
        };

    /// <summary>
    /// Возвращает список закупок с фильтрами по состоянию, дате создания и ответственному.
    /// </summary>
    /// <param name="status">Состояние закупки: <c>Open</c>, <c>Closed</c> или <c>Reported</c> (без учёта регистра).</param>
    /// <param name="from">Нижняя граница даты создания записи (включительно).</param>
    /// <param name="to">Верхняя граница даты создания записи (включительно).</param>
    /// <param name="responsible">Часть ФИО ответственного (без учёта регистра).</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Список закупок, отсортированный по дате создания (сначала новые).</returns>
    [HttpGet]
    [SwaggerOperation(
        Summary = "Список закупок",
        Description = "Возвращает закупки с необязательной фильтрацией по состоянию, дате создания и ответственному. Пагинация не применяется.")]
    [ProducesResponseType(typeof(IReadOnlyList<ProcurementListItemDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<ProcurementListItemDto>>> GetProcurements(
        [FromQuery] string? status,
        [FromQuery] DateOnly? from,
        [FromQuery] DateOnly? to,
        [FromQuery] string? responsible,
        CancellationToken cancellationToken)
    {
        IQueryable<ProcurementEntity> query = dbContext.Procurements.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(status))
        {
            string normalizedStatus = status.Trim().ToLowerInvariant();
            query = query.Where(procurement => procurement.State.ToLower() == normalizedStatus);
        }

        if (!string.IsNullOrWhiteSpace(responsible))
        {
            string normalizedResponsible = responsible.Trim().ToLowerInvariant();
            query = query.Where(procurement => procurement.Responsible != null
                                               && procurement.Responsible.ToLower().Contains(normalizedResponsible));
        }

        if (from.HasValue)
        {
            DateTime fromUtc = from.Value.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            query = query.Where(procurement => procurement.CreatedAt >= fromUtc);
        }

        if (to.HasValue)
        {
            DateTime toExclusiveUtc = to.Value.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            query = query.Where(procurement => procurement.CreatedAt < toExclusiveUtc);
        }

        List<ProcurementListItemDto> procurements = await query
            .OrderByDescending(procurement => procurement.CreatedAt)
            .Select(ProcurementProjection)
            .ToListAsync(cancellationToken);

        return Ok(procurements);
    }

    /// <summary>
    /// Возвращает детали закупки по номеру: свойства закупки, уникальных контрагентов
    /// и общее количество вложений.
    /// </summary>
    /// <param name="number">Номер закупки (может содержать кириллицу и дефисы).</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Детали закупки либо 404, если закупка не найдена.</returns>
    [HttpGet("{number}")]
    [SwaggerOperation(
        Summary = "Детали закупки по номеру",
        Description = "Возвращает закупку, список контрагентов, подавших предложения, и количество вложений.")]
    [ProducesResponseType(typeof(ProcurementDetailsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ProcurementDetailsDto>> GetProcurement(
        string number,
        CancellationToken cancellationToken)
    {
        ProcurementEntity? procurement = await dbContext.Procurements
            .AsNoTracking()
            .FirstOrDefaultAsync(entity => entity.Number == number, cancellationToken);

        if (procurement is null)
            return NotFound();

        var attachments = await dbContext.Attachments
            .AsNoTracking()
            .Where(attachment => attachment.ProcurementId == procurement.Id)
            .Select(attachment => new { attachment.Contractor, attachment.SavedAt })
            .ToListAsync(cancellationToken);

        // Уникальные контрагенты: вложения объявления (Contractor == null) не учитываются.
        List<ContractorDto> contractors = attachments
            .Where(attachment => !string.IsNullOrWhiteSpace(attachment.Contractor))
            .GroupBy(attachment => attachment.Contractor!.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(group => new ContractorDto
            {
                Name = group.Key,
                FirstSubmittedAt = group.Min(attachment => attachment.SavedAt)
            })
            .OrderBy(contractor => contractor.FirstSubmittedAt)
            .ThenBy(contractor => contractor.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return Ok(new ProcurementDetailsDto
        {
            Id = procurement.Id,
            Number = procurement.Number,
            Type = procurement.Type,
            Responsible = procurement.Responsible,
            Deadline = procurement.Deadline,
            State = procurement.State,
            CreatedAt = procurement.CreatedAt,
            UpdatedAt = procurement.UpdatedAt,
            Contractors = contractors,
            AttachmentCount = attachments.Count
        });
    }

    /// <summary>
    /// Возвращает список вложений закупки (документация объявления и предложения контрагентов).
    /// </summary>
    /// <param name="number">Номер закупки.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Список вложений либо 404, если закупка не найдена.</returns>
    [HttpGet("{number}/attachments")]
    [SwaggerOperation(
        Summary = "Вложения закупки",
        Description = "Возвращает все вложения закупки, отсортированные по времени сохранения.")]
    [ProducesResponseType(typeof(IReadOnlyList<AttachmentDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyList<AttachmentDto>>> GetAttachments(
        string number,
        CancellationToken cancellationToken)
    {
        Guid? procurementId = await dbContext.Procurements
            .AsNoTracking()
            .Where(procurement => procurement.Number == number)
            .Select(procurement => (Guid?)procurement.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (procurementId is null)
            return NotFound();

        List<AttachmentDto> attachments = await dbContext.Attachments
            .AsNoTracking()
            .Where(attachment => attachment.ProcurementId == procurementId)
            .OrderBy(attachment => attachment.SavedAt)
            .Select(attachment => new AttachmentDto
            {
                Id = attachment.Id,
                MessageId = attachment.MessageId,
                Contractor = attachment.Contractor,
                FileName = attachment.FileName,
                StoragePath = attachment.StoragePath,
                SavedAt = attachment.SavedAt
            })
            .ToListAsync(cancellationToken);

        return Ok(attachments);
    }

    /// <summary>
    /// Возвращает метаданные сформированного отчёта по закупке.
    /// </summary>
    /// <param name="number">Номер закупки.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Метаданные отчёта либо 404, если отчёт по закупке не сформирован.</returns>
    [HttpGet("{number}/report")]
    [SwaggerOperation(
        Summary = "Отчёт по закупке",
        Description = "Возвращает метаданные PDF-отчёта по закупке. Если отчёт не сформирован — 404.")]
    [ProducesResponseType(typeof(ReportDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ReportDto>> GetReport(
        string number,
        CancellationToken cancellationToken)
    {
        ReportDto? report = await dbContext.Reports
            .AsNoTracking()
            .Where(entity => entity.ProcurementNumber == number)
            .OrderByDescending(entity => entity.GeneratedAt)
            .Select(entity => new ReportDto
            {
                Id = entity.Id,
                ProcurementNumber = entity.ProcurementNumber,
                ReportPath = entity.ReportPath,
                GeneratedAt = entity.GeneratedAt
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (report is null)
            return NotFound();

        return Ok(report);
    }
}


