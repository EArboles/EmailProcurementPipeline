using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Procurement.Api.Contracts;
using Procurement.Data;
using Procurement.Data.Entities;
using Swashbuckle.AspNetCore.Annotations;

namespace Procurement.Api.Controllers;

/// <summary>
/// Отчёты (ТЗ §10): список сформированных отчётов с фильтрацией.
/// </summary>
/// <param name="dbContext">Контекст базы данных.</param>
[ApiController]
[Route("api/reports")]
[Tags("Reports")]
public sealed class ReportsController(ProcurementDbContext dbContext) : ControllerBase
{
    /// <summary>
    /// Возвращает список отчётов с необязательной фильтрацией по номеру закупки и дате генерации.
    /// </summary>
    /// <param name="procurementNumber">Номер закупки (без учёта регистра).</param>
    /// <param name="from">Нижняя граница даты генерации отчёта (включительно).</param>
    /// <param name="to">Верхняя граница даты генерации отчёта (включительно).</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Список отчётов, отсортированный по дате генерации (сначала новые).</returns>
    [HttpGet]
    [SwaggerOperation(
        Summary = "Список отчётов",
        Description = "Возвращает отчёты с необязательной фильтрацией по номеру закупки и дате генерации.")]
    [ProducesResponseType(typeof(IReadOnlyList<ReportDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<ReportDto>>> GetReports(
        [FromQuery] string? procurementNumber,
        [FromQuery] DateOnly? from,
        [FromQuery] DateOnly? to,
        CancellationToken cancellationToken)
    {
        IQueryable<ReportEntity> query = dbContext.Reports.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(procurementNumber))
        {
            string normalizedNumber = procurementNumber.Trim().ToLowerInvariant();
            query = query.Where(report => report.ProcurementNumber.ToLower() == normalizedNumber);
        }

        if (from.HasValue)
        {
            DateTime fromUtc = from.Value.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            query = query.Where(report => report.GeneratedAt >= fromUtc);
        }

        if (to.HasValue)
        {
            DateTime toExclusiveUtc = to.Value.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            query = query.Where(report => report.GeneratedAt < toExclusiveUtc);
        }

        List<ReportDto> reports = await query
            .OrderByDescending(report => report.GeneratedAt)
            .Select(report => new ReportDto
            {
                Id = report.Id,
                ProcurementNumber = report.ProcurementNumber,
                ReportPath = report.ReportPath,
                GeneratedAt = report.GeneratedAt
            })
            .ToListAsync(cancellationToken);

        return Ok(reports);
    }
}
