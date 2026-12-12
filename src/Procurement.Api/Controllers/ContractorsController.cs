using System.Linq.Expressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Procurement.Api.Contracts;
using Procurement.Data;
using Procurement.Data.Entities;
using Swashbuckle.AspNetCore.Annotations;

namespace Procurement.Api.Controllers;

/// <summary>
/// Контрагенты (ТЗ §10): список доменов с количеством закупок и закупки конкретного контрагента.
/// </summary>
/// <param name="dbContext">Контекст базы данных.</param>
[ApiController]
[Route("api/contractors")]
[Tags("Contractors")]
public sealed class ContractorsController(ProcurementDbContext dbContext) : ControllerBase
{
    /// <summary>
    /// Проекция закупки в элемент списка.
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
    /// Возвращает список доменов контрагентов с количеством закупок, по которым они подавали предложения.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Список контрагентов, отсортированный по количеству закупок (по убыванию).</returns>
    [HttpGet]
    [SwaggerOperation(
        Summary = "Список контрагентов",
        Description = "Возвращает домены контрагентов и количество закупок, по которым контрагент подавал предложения.")]
    [ProducesResponseType(typeof(IReadOnlyList<ContractorSummaryDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<ContractorSummaryDto>>> GetContractors(
        CancellationToken cancellationToken)
    {
        var attachments = await dbContext.Attachments
            .AsNoTracking()
            .Where(attachment => attachment.Contractor != null && attachment.ProcurementId != null)
            .Select(attachment => new { attachment.Contractor, attachment.ProcurementId })
            .ToListAsync(cancellationToken);

        List<ContractorSummaryDto> contractors = [.. attachments
            .Where(attachment => !string.IsNullOrWhiteSpace(attachment.Contractor))
            .GroupBy(attachment => attachment.Contractor!.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(group => new ContractorSummaryDto
            {
                Domain = group.Key,
                ProcurementCount = group.Select(attachment => attachment.ProcurementId!.Value).Distinct().Count()
            })
            .OrderByDescending(contractor => contractor.ProcurementCount)
            .ThenBy(contractor => contractor.Domain, StringComparer.OrdinalIgnoreCase)];

        return Ok(contractors);
    }

    /// <summary>
    /// Возвращает список закупок, по которым указанный контрагент подавал предложения.
    /// </summary>
    /// <param name="domain">Домен контрагента (без учёта регистра).</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Список закупок контрагента (пустой, если предложений нет).</returns>
    [HttpGet("{domain}/procurements")]
    [SwaggerOperation(
        Summary = "Закупки контрагента",
        Description = "Возвращает закупки, по которым контрагент с указанным доменом подавал предложения.")]
    [ProducesResponseType(typeof(IReadOnlyList<ProcurementListItemDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<ProcurementListItemDto>>> GetContractorProcurements(
        string domain,
        CancellationToken cancellationToken)
    {
        string normalizedDomain = domain.Trim().ToLowerInvariant();

        List<Guid> procurementIds = await dbContext.Attachments
            .AsNoTracking()
            // Сравнение через ToLower() транслируется EF Core в SQL lower(...) и выполняется в PostgreSQL.
            // StringComparison/string.Equals с StringComparison НЕ транслируются: на реальной СУБД запрос падал бы.
            .Where(attachment => attachment.Contractor != null
                                 && attachment.ProcurementId != null
                                 && attachment.Contractor.ToLower() == normalizedDomain)
            .Select(attachment => attachment.ProcurementId!.Value)
            .Distinct()
            .ToListAsync(cancellationToken);

        List<ProcurementListItemDto> procurements = await dbContext.Procurements
            .AsNoTracking()
            .Where(procurement => procurementIds.Contains(procurement.Id))
            .OrderByDescending(procurement => procurement.CreatedAt)
            .Select(ProcurementProjection)
            .ToListAsync(cancellationToken);

        return Ok(procurements);
    }
}
