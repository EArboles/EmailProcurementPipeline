using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;

using Procurement.Data;
using Procurement.Data.Entities;

namespace Procurement.Data.Tests;

/// <summary>
/// Юнит-тесты модели EF Core (провайдер InMemory): проверяют, что конфигурация
/// <see cref="ProcurementDbContext"/> соответствует модели данных из ТЗ §8 —
/// имена таблиц, строковое хранение enum-полей и уникальные индексы
/// (бизнес-ключ закупки, идемпотентность вложений, единственность отчёта).
/// </summary>
public sealed class ProcurementDbContextModelTests : IDisposable
{
    /// <summary>
    /// Контекст на InMemory-провайдере: модель строится тем же <see cref="ProcurementDbContext"/>,
    /// что и для PostgreSQL, поэтому метаданные можно проверять без реальной СУБД.
    /// </summary>
    private readonly ProcurementDbContext _context;

    /// <summary>
    /// Создаёт изолированный InMemory-контекст для проверки модели.
    /// </summary>
    public ProcurementDbContextModelTests()
    {
        DbContextOptions<ProcurementDbContext> options = new DbContextOptionsBuilder<ProcurementDbContext>()
            .UseInMemoryDatabase($"ProcurementDbContextModelTests_{Guid.NewGuid():N}")
            .Options;

        _context = new ProcurementDbContext(options);
    }

    /// <summary>
    /// Освобождает контекст БД.
    /// </summary>
    public void Dispose() => _context.Dispose();

    /// <summary>
    /// Возвращает метаданные сущности по её типу.
    /// </summary>
    /// <typeparam name="TEntity">Тип сущности.</typeparam>
    /// <returns>Метаданные сущности.</returns>
    private IEntityType GetEntityType<TEntity>()
        where TEntity : class =>
        _context.Model.FindEntityType(typeof(TEntity))
        ?? throw new InvalidOperationException($"Сущность {typeof(TEntity).Name} не найдена в модели.");

    /// <summary>
    /// Все сущности сопоставлены таблицам в нижнем регистре, как в ТЗ §8.
    /// </summary>
    /// <param name="entityType">Тип сущности модели.</param>
    /// <param name="expectedTableName">Ожидаемое имя таблицы.</param>
    [Theory]
    [InlineData(typeof(EmailEntity), "emails")]
    [InlineData(typeof(ProcurementEntity), "procurements")]
    [InlineData(typeof(AttachmentEntity), "attachments")]
    [InlineData(typeof(ReportEntity), "reports")]
    public void Model_MapsEntitiesToTablesFromSpec(Type entityType, string expectedTableName)
    {
        // Act
        string? tableName = _context.Model.FindEntityType(entityType)?.GetTableName();

        // Assert
        Assert.Equal(expectedTableName, tableName);
    }

    /// <summary>
    /// Статус и классификация письма хранятся строками (<c>HasConversion&lt;string&gt;</c>),
    /// чтобы значения в БД были читаемыми (ТЗ §8).
    /// </summary>
    /// <param name="propertyName">Имя проверяемого свойства.</param>
    /// <param name="expectedEnumType">Ожидаемый тип enum в модели.</param>
    [Theory]
    [InlineData(nameof(EmailEntity.Status), typeof(EmailStatus))]
    [InlineData(nameof(EmailEntity.Classification), typeof(EmailClassification))]
    public void Model_EmailEnumProperties_AreStoredAsString(string propertyName, Type expectedEnumType)
    {
        // Arrange
        IProperty property = GetEntityType<EmailEntity>().FindProperty(propertyName)
            ?? throw new InvalidOperationException($"Свойство {propertyName} не найдено в модели.");

        // Act
        CoreTypeMapping typeMapping = property.FindTypeMapping()
            ?? throw new InvalidOperationException($"Свойство {propertyName} не имеет маппинга типа.");

        // Assert
        Assert.NotNull(typeMapping.Converter);
        Assert.Equal(expectedEnumType, typeMapping.Converter!.ModelClrType);
        Assert.Equal(typeof(string), typeMapping.Converter.ProviderClrType);
    }

    /// <summary>
    /// Номер закупки — уникальный бизнес-ключ, на него построен уникальный индекс
    /// <c>IX_procurements_number</c> (ТЗ §7.1, §8).
    /// </summary>
    [Fact]
    public void Model_Procurements_HaveUniqueIndexOnNumber()
    {
        // Arrange
        IEntityType entityType = GetEntityType<ProcurementEntity>();

        // Act
        IIndex? index = entityType.GetIndexes()
            .SingleOrDefault(candidate => candidate.Properties.Count == 1
                                          && candidate.Properties[0].Name == nameof(ProcurementEntity.Number));

        // Assert
        Assert.NotNull(index);
        Assert.True(index.IsUnique);
        Assert.Equal("IX_procurements_number", index.GetDatabaseName());
    }

    /// <summary>
    /// Идемпотентность вложений обеспечивается уникальным индексом
    /// по паре <c>(MessageId, FileName)</c> (ТЗ §4.1, §8).
    /// </summary>
    [Fact]
    public void Model_Attachments_HaveUniqueIndexOnMessageIdAndFileName()
    {
        // Arrange
        IEntityType entityType = GetEntityType<AttachmentEntity>();

        // Act
        IIndex? index = entityType.GetIndexes()
            .SingleOrDefault(candidate => candidate.Properties.Count == 2
                                          && candidate.Properties[0].Name == nameof(AttachmentEntity.MessageId)
                                          && candidate.Properties[1].Name == nameof(AttachmentEntity.FileName));

        // Assert
        Assert.NotNull(index);
        Assert.True(index.IsUnique);
        Assert.Equal("IX_attachments_message_id_file_name", index.GetDatabaseName());
    }

    /// <summary>
    /// Один номер закупки — один актуальный отчёт: уникальный индекс
    /// <c>IX_reports_procurement_number</c> (ТЗ §8, §3.3.1).
    /// </summary>
    [Fact]
    public void Model_Reports_HaveUniqueIndexOnProcurementNumber()
    {
        // Arrange
        IEntityType entityType = GetEntityType<ReportEntity>();

        // Act
        IIndex? index = entityType.GetIndexes()
            .SingleOrDefault(candidate => candidate.Properties.Count == 1
                                          && candidate.Properties[0].Name == nameof(ReportEntity.ProcurementNumber));

        // Assert
        Assert.NotNull(index);
        Assert.True(index.IsUnique);
        Assert.Equal("IX_reports_procurement_number", index.GetDatabaseName());
    }

    /// <summary>
    /// Вложения связаны с письмом внешним ключом с каскадным удалением:
    /// удаление письма удаляет его вложения (ТЗ §8).
    /// </summary>
    [Fact]
    public void Model_Attachments_HaveCascadeDeleteFromEmail()
    {
        // Arrange
        IEntityType entityType = GetEntityType<AttachmentEntity>();

        // Act
        IForeignKey foreignKey = Assert.Single(
            entityType.GetForeignKeys().Where(key =>
                key.PrincipalEntityType.ClrType == typeof(EmailEntity)));

        // Assert
        Assert.Equal(DeleteBehavior.Cascade, foreignKey.DeleteBehavior);
        Assert.Equal(nameof(AttachmentEntity.MessageId), foreignKey.Properties[0].Name);
    }
}
