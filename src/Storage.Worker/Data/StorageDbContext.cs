using Microsoft.EntityFrameworkCore;
using Storage.Worker.Data.Entities;

namespace Storage.Worker.Data;

/// <summary>
/// Контекст базы данных Storage.Worker (PostgreSQL, модель данных — ТЗ §8).
/// </summary>
/// <param name="options">Опции контекста базы данных.</param>
public class StorageDbContext(DbContextOptions<StorageDbContext> options) : DbContext(options)
{
    /// <summary>
    /// Письма (таблица <c>emails</c>).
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

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        
        // Убеждаемся, что таблица называется emails (как в ТЗ)
        modelBuilder.Entity<EmailEntity>().ToTable("emails");

        // Статус и классификация хранятся строками для читаемости в БД (ТЗ §8).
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
    }
}