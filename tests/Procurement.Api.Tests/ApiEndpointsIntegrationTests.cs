using System.Net;
using System.Net.Http.Json;
using Procurement.Api.Contracts;

namespace Procurement.Api.Tests;

/// <summary>
/// Интеграционные тесты эндпоинтов <c>Procurement.Api</c> (ТЗ §10): health-check, просмотр закупок
/// и отчётов, ручной запуск дайджеста. Хост поднимается <see cref="ApiWebApplicationFactory"/>
/// без PostgreSQL и RabbitMQ.
/// </summary>
[Trait("Category", "Integration")]
public sealed class ApiEndpointsIntegrationTests : IClassFixture<ApiWebApplicationFactory>
{
    /// <summary>HTTP-клиент тестового хоста.</summary>
    private readonly HttpClient _client;

    /// <summary>
    /// Создаёт клиент тестового хоста и заполняет тестовую БД.
    /// </summary>
    /// <param name="factory">Фабрика тестового хоста (создаётся xUnit).</param>
    public ApiEndpointsIntegrationTests(ApiWebApplicationFactory factory) =>
        _client = factory.CreateSeededClient();

    /// <summary>
    /// Health-check возвращает 200 и статус <c>Healthy</c> (проверка доступности БД).
    /// </summary>
    [Fact]
    public async Task Health_ReturnsHealthy()
    {
        // Act
        HttpResponseMessage response = await _client.GetAsync("/health");

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", (await response.Content.ReadAsStringAsync()).Trim());
    }

    /// <summary>
    /// Список закупок содержит обе засеянные закупки (ТЗ §10).
    /// </summary>
    [Fact]
    public async Task GetProcurements_ReturnsSeededProcurements()
    {
        // Act
        List<ProcurementListItemDto>? procurements =
            await _client.GetFromJsonAsync<List<ProcurementListItemDto>>("/api/procurements");

        // Assert
        Assert.NotNull(procurements);
        Assert.Equal(2, procurements!.Count);
        Assert.Contains(procurements, item => item.Number == ApiWebApplicationFactory.ProcurementNumber);
        Assert.Contains(procurements, item => item.Number == ApiWebApplicationFactory.RebookingNumber);
    }

    /// <summary>
    /// Детали закупки находятся по номеру с кириллицей и дефисами, переданному в URL
    /// в процентном кодировании; в ответе — уникальные контрагенты.
    /// </summary>
    [Fact]
    public async Task GetProcurementByNumber_CyrillicNumber_ReturnsDetailsWithContractors()
    {
        // Arrange
        string url = $"/api/procurements/{Uri.EscapeDataString(ApiWebApplicationFactory.ProcurementNumber)}";

        // Act
        HttpResponseMessage response = await _client.GetAsync(url);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        ProcurementDetailsDto? details = await response.Content.ReadFromJsonAsync<ProcurementDetailsDto>();
        Assert.NotNull(details);
        Assert.Equal(ApiWebApplicationFactory.ProcurementNumber, details!.Number);

        ContractorDto contractor = Assert.Single(details.Contractors);
        Assert.Equal(ApiWebApplicationFactory.ContractorName, contractor.Name);
    }

    /// <summary>
    /// Неизвестный номер закупки возвращает 404 (ТЗ §10).
    /// </summary>
    [Fact]
    public async Task GetProcurementByNumber_UnknownNumber_ReturnsNotFound()
    {
        // Arrange
        string url = $"/api/procurements/{Uri.EscapeDataString(ApiWebApplicationFactory.UnknownNumber)}";

        // Act
        HttpResponseMessage response = await _client.GetAsync(url);

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    /// <summary>
    /// Список отчётов содержит засеянную запись о сформированном отчёте (ТЗ §10).
    /// </summary>
    [Fact]
    public async Task GetReports_ReturnsSeededReport()
    {
        // Act
        List<ReportDto>? reports = await _client.GetFromJsonAsync<List<ReportDto>>("/api/reports");

        // Assert
        Assert.NotNull(reports);
        ReportDto report = Assert.Single(reports!);
        Assert.Equal(ApiWebApplicationFactory.ProcurementNumber, report.ProcurementNumber);
    }

    /// <summary>
    /// Ручной запуск дайджеста публикует команду и возвращает 202 Accepted
    /// с идентификатором корреляции (ТЗ §10).
    /// </summary>
    [Fact]
    public async Task PostDigestTrigger_ReturnsAcceptedWithCorrelationId()
    {
        // Act
        HttpResponseMessage response = await _client.PostAsync("/api/digest/trigger", content: null);

        // Assert
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);

        DigestTriggerResponse? payload = await response.Content.ReadFromJsonAsync<DigestTriggerResponse>();
        Assert.NotNull(payload);
        Assert.True(Guid.TryParse(payload!.CorrelationId, out Guid _), "CorrelationId должен быть GUID");
        Assert.True(payload.RequestedAt > DateTime.UtcNow.AddMinutes(-5));
    }
}
