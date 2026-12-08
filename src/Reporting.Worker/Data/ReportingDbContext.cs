using Microsoft.EntityFrameworkCore;
using Reporting.Worker.Data.Entities;

namespace Reporting.Worker.Data;

/// <summary>
/// Контекст базы данных Reporting.Worker (PostgreSQL, модель данных — ТЗ §8).
/// </summary>
/// <param name="options">Опции контекста базы данных.</param>
public class ReportingDbContext(DbContextOptions<ReportingDbContext> options) : DbContext(options)
{
    /// <summary>
    /// Сформированные отчёты (таблица <c>reports</c>, ТЗ §8).
    /// </summary>
    public DbSet<ReportEntity> Reports => Set<ReportEntity>();

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // Таблица отчётов и уникальный индекс по номеру закупки: один номер — один актуальный отчёт
        // (повторная генерация обновляет существующую запись, а не создаёт дубликат).
        modelBuilder.Entity<ReportEntity>().ToTable("reports");
        modelBuilder.Entity<ReportEntity>()
            .HasIndex(report => report.ProcurementNumber)
            .IsUnique()
            .HasDatabaseName("IX_reports_procurement_number");
    }
}
