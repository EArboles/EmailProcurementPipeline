using Microsoft.EntityFrameworkCore;

using Procurement.Data.Entities;

namespace Procurement.Data;

/// <summary>
/// Единый контекст базы данных системы (PostgreSQL, модель данных — ТЗ §8).
/// Объединяет таблицы всех сервисов: письма, закупки, вложения и отчёты находятся
/// в одной базе данных <c>procurement_db</c>, поэтому и контекст один.
/// </summary>
/// <param name="options">Опции контекста базы данных.</param>
public class ProcurementDbContext(DbContextOptions<ProcurementDbContext> options) : DbContext(options)
{
    /// <summary>
    /// Письма (таблица <c>emails</c>, ТЗ §8).
    /// </summary>
    public DbSet<EmailEntity> Emails => Set<EmailEntity>();

    /// <summary>
    /// Закупки (таблица <c>procurements</c>, ТЗ §8).
    /// </summary>
    public DbSet<ProcurementEntity> Procurements => Set<ProcurementEntity>();

    /// <summary>
    /// Вложения писем (таблица <c>attachments</c>, ТЗ §8).
    /// </summary>
    public DbSet<AttachmentEntity> Attachments => Set<AttachmentEntity>();

    /// <summary>
    /// Сформированные отчёты (таблица <c>reports</c>, ТЗ §8).
    /// </summary>
    public DbSet<ReportEntity> Reports => Set<ReportEntity>();

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // Письма: таблица emails (как в ТЗ) и строковое хранение статуса и классификации
        // для читаемости значений в БД (ТЗ §8).
        modelBuilder.Entity<EmailEntity>().ToTable("emails");
        modelBuilder.Entity<EmailEntity>()
            .Property(email => email.Status)
            .HasConversion<string>();
        modelBuilder.Entity<EmailEntity>()
            .Property(email => email.Classification)
            .HasConversion<string>();

        // Таблица закупок и уникальный бизнес-ключ «один номер — одна закупка» (ТЗ §7.1, §8).
        modelBuilder.Entity<ProcurementEntity>().ToTable("procurements");
        modelBuilder.Entity<ProcurementEntity>()
            .HasIndex(procurement => procurement.Number)
            .IsUnique()
            .HasDatabaseName("IX_procurements_number");

        // Таблица вложений и уникальность (MessageId, FileName) для идемпотентности (ТЗ §8).
        modelBuilder.Entity<AttachmentEntity>().ToTable("attachments");
        modelBuilder.Entity<AttachmentEntity>()
            .HasOne(attachment => attachment.Email)
            .WithMany()
            .HasForeignKey(attachment => attachment.MessageId)
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<AttachmentEntity>()
            .HasIndex(attachment => new { attachment.MessageId, attachment.FileName })
            .IsUnique()
            .HasDatabaseName("IX_attachments_message_id_file_name");

        // Таблица отчётов и уникальный индекс по номеру закупки: один номер — один актуальный отчёт
        // (повторная генерация обновляет существующую запись, а не создаёт дубликат).
        modelBuilder.Entity<ReportEntity>().ToTable("reports");
        modelBuilder.Entity<ReportEntity>()
            .HasIndex(report => report.ProcurementNumber)
            .IsUnique()
            .HasDatabaseName("IX_reports_procurement_number");
    }
}
