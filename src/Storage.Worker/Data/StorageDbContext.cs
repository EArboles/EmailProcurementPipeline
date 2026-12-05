using Microsoft.EntityFrameworkCore;
using Storage.Worker.Data.Entities;

namespace Storage.Worker.Data;

public class StorageDbContext(DbContextOptions<StorageDbContext> options) : DbContext(options)
{
    public DbSet<EmailEntity> Emails => Set<EmailEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        
        // Убеждаемся, что таблица называется emails (как в ТЗ)
        modelBuilder.Entity<EmailEntity>().ToTable("emails");
    }
}