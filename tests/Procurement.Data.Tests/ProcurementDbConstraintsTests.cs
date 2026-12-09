using System.Data.Common;

using Microsoft.EntityFrameworkCore;

using Npgsql;

using Procurement.Data.Entities;
using Procurement.Testing;

namespace Procurement.Data.Tests;

/// <summary>
/// Интеграционные тесты ограничений PostgreSQL (Testcontainers): InMemory-провайдер
/// не проверяет индексы и внешние ключи, поэтому уникальность бизнес-ключа закупки,
/// идемпотентность вложений, единственность отчёта и каскадное удаление проверяются
/// на реальной СУБД с миграциями из <c>Procurement.Data/Migrations</c> (ТЗ §4.1, §7.1, §8).
/// </summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Integration")]
public sealed class ProcurementDbConstraintsTests : IAsyncLifetime
{
    /// <summary>
    /// Фикстура с запущенным контейнером PostgreSQL.
    /// </summary>
    private readonly PostgreSqlContainerFixture _fixture;

    /// <summary>
    /// Инициализирует тестовый класс фикстурой контейнера PostgreSQL.
    /// </summary>
    /// <param name="fixture">Фикстура контейнера (создаётся xUnit).</param>
    public ProcurementDbConstraintsTests(PostgreSqlContainerFixture fixture) => _fixture = fixture;

    /// <summary>
    /// Очищает таблицы перед каждым тестом, чтобы ограничения проверялись на пустой БД.
    /// </summary>
    /// <returns>Задача, завершающаяся после очистки.</returns>
    public Task InitializeAsync() => _fixture.ResetDatabaseAsync();

    /// <summary>
    /// Дополнительная очистка после теста не требуется: контейнером управляет фикстура.
    /// </summary>
    /// <returns>Завершённая задача.</returns>
    public Task DisposeAsync() => Task.CompletedTask;

    /// <summary>
    /// Создаёт новое письмо с уникальным <c>MessageId</c>.
    /// </summary>
    /// <param name="messageId">Идентификатор письма (по умолчанию — новый).</param>
    /// <returns>Сущность письма.</returns>
    private static EmailEntity CreateEmail(Guid? messageId = null) => new()
    {
        MessageId = messageId ?? Guid.NewGuid(),
        FromAddress = "contractor@romashka.ru",
        Subject = "Коммерческое предложение",
        Status = EmailStatus.Processed,
        Classification = EmailClassification.Proposal,
        ReceivedAt = DateTime.UtcNow,
        ProcessedAt = DateTime.UtcNow
    };

    /// <summary>
    /// Проверяет, что операция завершилась нарушением уникального индекса PostgreSQL
    /// (<c>23505</c>), то есть ограничение действительно существует в БД.
    /// </summary>
    /// <param name="action">Операция сохранения, которая должна нарушить уникальность.</param>
    /// <returns>Задача проверки.</returns>
    private static async Task AssertUniqueViolationAsync(Func<Task> action)
    {
        DbUpdateException exception = await Assert.ThrowsAsync<DbUpdateException>(action);
        PostgresException postgresException = Assert.IsType<PostgresException>(exception.InnerException);

        Assert.Equal(PostgresErrorCodes.UniqueViolation, postgresException.SqlState);
    }

    /// <summary>
    /// «Один номер — одна закупка»: вставка второй закупки с тем же номером отклоняется
    /// уникальным индексом <c>IX_procurements_number</c> (ТЗ §7.1, §8).
    /// </summary>
    [Fact]
    public async Task Procurements_DuplicateNumber_IsRejectedByUniqueIndex()
    {
        // Arrange
        const string number = "ЗК-2024-000001";

        await using ProcurementDbContext dbContext = _fixture.CreateDbContext();

        dbContext.Procurements.Add(new ProcurementEntity { Number = number, Type = "Primary", State = "Open" });
        await dbContext.SaveChangesAsync();

        dbContext.Procurements.Add(new ProcurementEntity { Number = number, Type = "Rebooking", State = "Open" });

        // Act & Assert
        await AssertUniqueViolationAsync(() => dbContext.SaveChangesAsync());
    }

    /// <summary>
    /// Идемпотентность вложений: повторное сохранение файла с тем же именем
    /// для того же письма отклоняется индексом <c>IX_attachments_message_id_file_name</c> (ТЗ §4.1, §8).
    /// </summary>
    [Fact]
    public async Task Attachments_DuplicateMessageIdAndFileName_AreRejectedByUniqueIndex()
    {
        // Arrange
        EmailEntity email = CreateEmail();

        await using ProcurementDbContext dbContext = _fixture.CreateDbContext();

        dbContext.Emails.Add(email);
        dbContext.Attachments.Add(new AttachmentEntity
        {
            MessageId = email.MessageId,
            FileName = "proposal.pdf",
            StoragePath = "2024/ЗК-2024-000001/romashka.ru/proposal.pdf"
        });
        await dbContext.SaveChangesAsync();

        dbContext.Attachments.Add(new AttachmentEntity
        {
            MessageId = email.MessageId,
            FileName = "proposal.pdf",
            StoragePath = "2024/ЗК-2024-000001/romashka.ru/proposal.pdf"
        });

        // Act & Assert
        await AssertUniqueViolationAsync(() => dbContext.SaveChangesAsync());
    }

    /// <summary>
    /// Одинаковые имена файлов от разных писем допустимы: уникальность вложений
    /// проверяется только в рамках одного <c>MessageId</c> (ТЗ §4.1).
    /// </summary>
    [Fact]
    public async Task Attachments_SameFileNameForDifferentMessages_AreAllowed()
    {
        // Arrange
        EmailEntity firstEmail = CreateEmail();
        EmailEntity secondEmail = CreateEmail();

        await using ProcurementDbContext dbContext = _fixture.CreateDbContext();

        dbContext.Emails.AddRange(firstEmail, secondEmail);
        dbContext.Attachments.AddRange(
            new AttachmentEntity
            {
                MessageId = firstEmail.MessageId,
                FileName = "proposal.pdf",
                StoragePath = "2024/ЗК-2024-000001/romashka.ru/proposal.pdf"
            },
            new AttachmentEntity
            {
                MessageId = secondEmail.MessageId,
                FileName = "proposal.pdf",
                StoragePath = "2024/ЗК-2024-000001/alfa.ru/proposal.pdf"
            });

        // Act
        await dbContext.SaveChangesAsync();

        // Assert
        Assert.Equal(2, await dbContext.Attachments.CountAsync());
    }

    /// <summary>
    /// Один номер закупки — один отчёт: повторная запись отчёта по тому же номеру
    /// отклоняется индексом <c>IX_reports_procurement_number</c> (ТЗ §8).
    /// </summary>
    [Fact]
    public async Task Reports_DuplicateProcurementNumber_AreRejectedByUniqueIndex()
    {
        // Arrange
        const string number = "ЗК-2024-000002";

        await using ProcurementDbContext dbContext = _fixture.CreateDbContext();

        dbContext.Reports.Add(new ReportEntity
        {
            ProcurementNumber = number,
            ReportPath = "2024/ЗК-2024-000002/report.pdf"
        });
        await dbContext.SaveChangesAsync();

        dbContext.Reports.Add(new ReportEntity
        {
            ProcurementNumber = number,
            ReportPath = "2024/ЗК-2024-000002/report-v2.pdf"
        });

        // Act & Assert
        await AssertUniqueViolationAsync(() => dbContext.SaveChangesAsync());
    }

    /// <summary>
    /// Каскадное удаление: удаление письма удаляет его вложения на уровне СУБД
    /// (внешний ключ <c>FK_attachments_emails_MessageId</c>, ТЗ §8).
    /// </summary>
    [Fact]
    public async Task DeletingEmail_CascadesToAttachments()
    {
        // Arrange
        Guid messageId = Guid.NewGuid();

        await using (ProcurementDbContext seedContext = _fixture.CreateDbContext())
        {
            seedContext.Emails.Add(CreateEmail(messageId));
            seedContext.Attachments.AddRange(
                new AttachmentEntity
                {
                    MessageId = messageId,
                    FileName = "proposal.pdf",
                    StoragePath = "2024/ЗК-2024-000003/romashka.ru/proposal.pdf"
                },
                new AttachmentEntity
                {
                    MessageId = messageId,
                    FileName = "price-list.pdf",
                    StoragePath = "2024/ЗК-2024-000003/romashka.ru/price-list.pdf"
                });

            await seedContext.SaveChangesAsync();
        }

        // Act
        await using (ProcurementDbContext deleteContext = _fixture.CreateDbContext())
        {
            EmailEntity email = await deleteContext.Emails.SingleAsync(entity => entity.MessageId == messageId);

            deleteContext.Emails.Remove(email);
            await deleteContext.SaveChangesAsync();
        }

        // Assert
        await using ProcurementDbContext verifyContext = _fixture.CreateDbContext();

        Assert.Equal(0, await verifyContext.Emails.CountAsync());
        Assert.Equal(0, await verifyContext.Attachments.CountAsync());
    }

    /// <summary>
    /// Статус и классификация письма действительно хранятся в PostgreSQL текстом
    /// (а не числами), как требует ТЗ §8.
    /// </summary>
    [Fact]
    public async Task EmailStatusAndClassification_AreStoredAsText()
    {
        // Arrange
        await using ProcurementDbContext dbContext = _fixture.CreateDbContext();

        dbContext.Emails.Add(CreateEmail());
        await dbContext.SaveChangesAsync();

        // Act
        await dbContext.Database.OpenConnectionAsync();

        await using DbCommand command = dbContext.Database.GetDbConnection().CreateCommand();
        command.CommandText = "SELECT \"Status\", \"Classification\" FROM emails LIMIT 1";

        await using DbDataReader reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());

        string status = reader.GetString(0);
        string classification = reader.GetString(1);

        // Assert
        Assert.Equal(nameof(EmailStatus.Processed), status);
        Assert.Equal(nameof(EmailClassification.Proposal), classification);
    }
}
