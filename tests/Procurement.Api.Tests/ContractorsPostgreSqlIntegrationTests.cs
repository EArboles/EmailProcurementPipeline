using System.Net;
using System.Net.Http.Json;
using Procurement.Api.Contracts;
using Procurement.Data;
using Procurement.Data.Entities;
using Procurement.Testing;

namespace Procurement.Api.Tests;

/// <summary>
/// Интеграционные тесты эндпоинта контрагентов на реальном PostgreSQL (Testcontainers).
/// InMemory-провайдер выполняет сравнение строк на клиенте и скрывает нетранслируемые выражения,
/// поэтому фильтрация по домену без учёта регистра проверяется на настоящей СУБД (ТЗ §10).
/// </summary>
/// <param name="fixture">Фикстура контейнера PostgreSQL (создаётся xUnit).</param>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Integration")]
public sealed class ContractorsPostgreSqlIntegrationTests(PostgreSqlContainerFixture fixture) : IAsyncLifetime
{
    /// <summary>Номер тестовой закупки.</summary>
    private const string ProcurementNumber = "ЗК-2024-900001";

    /// <summary>Домен контрагента в верхнем регистре — в БД домены могут храниться в любом регистре.</summary>
    private const string StoredDomain = "ROMASHKA.RU";

    /// <summary>Фикстура с запущенным контейнером PostgreSQL.</summary>
    private readonly PostgreSqlContainerFixture _fixture = fixture;

    /// <summary>Фабрика API, подключённая к контейнеру PostgreSQL.</summary>
    private PostgresApiWebApplicationFactory _factory = null!;

    /// <summary>HTTP-клиент тестового хоста.</summary>
    private HttpClient _client = null!;

    /// <summary>
    /// Очищает БД, поднимает тестовый хост на PostgreSQL и засеивает закупку с вложением контрагента.
    /// </summary>
    /// <returns>Задача, завершающаяся после подготовки теста.</returns>
    public async Task InitializeAsync()
    {
        await _fixture.ResetDatabaseAsync();

        ProcurementEntity procurement = new()
        {
            Number = ProcurementNumber,
            Type = "Primary",
            Responsible = "Иванов И.И.",
            State = "Open",
            CreatedAt = DateTime.UtcNow.AddDays(-1),
            UpdatedAt = DateTime.UtcNow.AddDays(-1)
        };

        Guid messageId = Guid.NewGuid();

        await using ProcurementDbContext dbContext = _fixture.CreateDbContext();

        dbContext.Procurements.Add(procurement);
        dbContext.Emails.Add(new EmailEntity
        {
            MessageId = messageId,
            FromAddress = "manager@romashka.ru",
            Subject = $"Коммерческое предложение {ProcurementNumber}",
            Status = EmailStatus.Processed,
            Classification = EmailClassification.Proposal,
            ReceivedAt = DateTime.UtcNow.AddHours(-2),
            ProcessedAt = DateTime.UtcNow.AddHours(-2)
        });
        dbContext.Attachments.Add(new AttachmentEntity
        {
            MessageId = messageId,
            ProcurementId = procurement.Id,
            Contractor = StoredDomain,
            FileName = "proposal.pdf",
            StoragePath = $"2024/{ProcurementNumber}/romashka.ru/proposal.pdf",
            SavedAt = DateTime.UtcNow.AddHours(-2)
        });

        await dbContext.SaveChangesAsync();

        _factory = new PostgresApiWebApplicationFactory(_fixture.ConnectionString);
        _client = _factory.CreateClient();
    }

    /// <summary>
    /// Освобождает HTTP-клиент и фабрику; контейнером управляет фикстура коллекции.
    /// </summary>
    /// <returns>Задача, завершающаяся после освобождения ресурсов.</returns>
    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    /// <summary>
    /// Поиск закупок контрагента по домену без учёта регистра транслируется в SQL
    /// (<c>lower(contractor) = @domain</c>) и возвращает закупку, сохранённую в верхнем регистре.
    /// </summary>
    [Fact]
    public async Task GetContractorProcurements_MatchesDomainIgnoringCase_OnPostgreSql()
    {
        // Act
        List<ProcurementListItemDto>? lowerCase = await _client.GetFromJsonAsync<List<ProcurementListItemDto>>(
            $"/api/contractors/{Uri.EscapeDataString(StoredDomain.ToLowerInvariant())}/procurements");
        List<ProcurementListItemDto>? upperCase = await _client.GetFromJsonAsync<List<ProcurementListItemDto>>(
            $"/api/contractors/{Uri.EscapeDataString(StoredDomain)}/procurements");

        // Assert
        Assert.NotNull(lowerCase);
        Assert.Equal(ProcurementNumber, Assert.Single(lowerCase!).Number);

        Assert.NotNull(upperCase);
        Assert.Equal(ProcurementNumber, Assert.Single(upperCase!).Number);
    }

    /// <summary>
    /// Неизвестный домен возвращает пустой список (200), а не ошибку трансляции запроса.
    /// </summary>
    [Fact]
    public async Task GetContractorProcurements_UnknownDomain_ReturnsEmptyListOnPostgreSql()
    {
        // Act
        HttpResponseMessage response = await _client.GetAsync(
            $"/api/contractors/{Uri.EscapeDataString("unknown-domain.local")}/procurements");

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        List<ProcurementListItemDto>? procurements =
            await response.Content.ReadFromJsonAsync<List<ProcurementListItemDto>>();
        Assert.NotNull(procurements);
        Assert.Empty(procurements!);
    }
}
