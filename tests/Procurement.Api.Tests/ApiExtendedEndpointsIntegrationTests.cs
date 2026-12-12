using System.Net;
using System.Net.Http.Json;
using Procurement.Api.Contracts;

namespace Procurement.Api.Tests;

/// <summary>
/// Интеграционные тесты расширенных эндпоинтов <c>Procurement.Api</c>: фильтрация закупок,
/// вложенные ресурсы, контрагенты, отчёты, дайджест и Dead Letter Queue (ТЗ §4.2, §10).
/// Хост поднимается <see cref="ApiWebApplicationFactory"/> без PostgreSQL и RabbitMQ.
/// </summary>
[Trait("Category", "Integration")]
public sealed class ApiExtendedEndpointsIntegrationTests : IClassFixture<ApiWebApplicationFactory>
{
    /// <summary>HTTP-клиент тестового хоста.</summary>
    private readonly HttpClient _client;

    /// <summary>
    /// Создаёт клиент тестового хоста и заполняет тестовую БД.
    /// </summary>
    /// <param name="factory">Фабрика тестового хоста (создаётся xUnit).</param>
    public ApiExtendedEndpointsIntegrationTests(ApiWebApplicationFactory factory) =>
        _client = factory.CreateSeededClient();

    /// <summary>
    /// Кодирует номер закупки для использования в URL.
    /// </summary>
    /// <param name="value">Номер закупки или домен.</param>
    /// <returns>URL-кодированное значение.</returns>
    private static string Encode(string value) => Uri.EscapeDataString(value);

    /// <summary>
    /// Фильтр по состоянию возвращает только закупки в указанном состоянии (без учёта регистра).
    /// </summary>
    [Fact]
    public async Task GetProcurements_WithStatusFilter_ReturnsOnlyMatching()
    {
        // Act
        List<ProcurementListItemDto>? procurements =
            await _client.GetFromJsonAsync<List<ProcurementListItemDto>>("/api/procurements?status=open");

        // Assert
        Assert.NotNull(procurements);
        ProcurementListItemDto procurement = Assert.Single(procurements!);
        Assert.Equal(ApiWebApplicationFactory.RebookingNumber, procurement.Number);
    }

    /// <summary>
    /// Фильтр по ответственному ищет подстроку без учёта регистра.
    /// </summary>
    [Fact]
    public async Task GetProcurements_WithResponsibleFilter_ReturnsOnlyMatching()
    {
        // Act
        List<ProcurementListItemDto>? procurements =
            await _client.GetFromJsonAsync<List<ProcurementListItemDto>>("/api/procurements?responsible=петров");

        // Assert
        Assert.NotNull(procurements);
        ProcurementListItemDto procurement = Assert.Single(procurements!);
        Assert.Equal(ApiWebApplicationFactory.RebookingNumber, procurement.Number);
    }

    /// <summary>
    /// Фильтр по дате создания ограничивает список указанным диапазоном.
    /// </summary>
    [Fact]
    public async Task GetProcurements_WithDateRange_ReturnsOnlyProcurementsInRange()
    {
        // Arrange
        DateOnly today = DateOnly.FromDateTime(DateTime.UtcNow);
        string from = today.AddDays(-2).ToString("yyyy-MM-dd");

        // Act
        List<ProcurementListItemDto>? fromProcurements = await _client
            .GetFromJsonAsync<List<ProcurementListItemDto>>($"/api/procurements?from={from}");
        List<ProcurementListItemDto>? toProcurements = await _client
            .GetFromJsonAsync<List<ProcurementListItemDto>>($"/api/procurements?to={from}");

        // Assert
        Assert.NotNull(fromProcurements);
        Assert.Equal(ApiWebApplicationFactory.RebookingNumber, Assert.Single(fromProcurements!).Number);

        Assert.NotNull(toProcurements);
        Assert.Equal(ApiWebApplicationFactory.ProcurementNumber, Assert.Single(toProcurements!).Number);
    }

    /// <summary>
    /// Детали закупки содержат количество вложений.
    /// </summary>
    [Fact]
    public async Task GetProcurementDetails_IncludesAttachmentCount()
    {
        // Act
        ProcurementDetailsDto? details = await _client
            .GetFromJsonAsync<ProcurementDetailsDto>($"/api/procurements/{Encode(ApiWebApplicationFactory.ProcurementNumber)}");

        // Assert
        Assert.NotNull(details);
        Assert.Equal(2, details!.AttachmentCount);
    }

    /// <summary>
    /// Список вложений возвращает документацию и предложение контрагента.
    /// </summary>
    [Fact]
    public async Task GetAttachments_ReturnsAllProcurementAttachments()
    {
        // Act
        List<AttachmentDto>? attachments = await _client.GetFromJsonAsync<List<AttachmentDto>>(
            $"/api/procurements/{Encode(ApiWebApplicationFactory.ProcurementNumber)}/attachments");

        // Assert
        Assert.NotNull(attachments);
        Assert.Equal(2, attachments!.Count);
        Assert.Contains(attachments, attachment => attachment.FileName == "documentation.pdf");
        Assert.Contains(attachments, attachment => attachment.FileName == "proposal.pdf");
    }

    /// <summary>
    /// Вложения неизвестной закупки возвращают 404.
    /// </summary>
    [Fact]
    public async Task GetAttachments_UnknownProcurement_ReturnsNotFound()
    {
        // Act
        HttpResponseMessage response = await _client.GetAsync(
            $"/api/procurements/{Encode(ApiWebApplicationFactory.UnknownNumber)}/attachments");

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    /// <summary>
    /// Метаданные отчёта возвращаются для закупки, по которой отчёт сформирован.
    /// </summary>
    [Fact]
    public async Task GetProcurementReport_ExistingReport_ReturnsMetadata()
    {
        // Act
        ReportDto? report = await _client.GetFromJsonAsync<ReportDto>(
            $"/api/procurements/{Encode(ApiWebApplicationFactory.ProcurementNumber)}/report");

        // Assert
        Assert.NotNull(report);
        Assert.Equal(ApiWebApplicationFactory.ProcurementNumber, report!.ProcurementNumber);
    }

    /// <summary>
    /// Если отчёт по закупке не сформирован, эндпоинт возвращает 404.
    /// </summary>
    [Fact]
    public async Task GetProcurementReport_MissingReport_ReturnsNotFound()
    {
        // Act
        HttpResponseMessage response = await _client.GetAsync(
            $"/api/procurements/{Encode(ApiWebApplicationFactory.RebookingNumber)}/report");

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    /// <summary>
    /// Список контрагентов содержит домены с количеством закупок.
    /// </summary>
    [Fact]
    public async Task GetContractors_ReturnsDomainsWithProcurementCounts()
    {
        // Act
        List<ContractorSummaryDto>? contractors =
            await _client.GetFromJsonAsync<List<ContractorSummaryDto>>("/api/contractors");

        // Assert
        Assert.NotNull(contractors);
        Assert.Equal(2, contractors!.Count);

        ContractorSummaryDto primaryContractor = Assert.Single(
            contractors, contractor => contractor.Domain == ApiWebApplicationFactory.ContractorName);
        Assert.Equal(1, primaryContractor.ProcurementCount);

        ContractorSummaryDto secondContractor = Assert.Single(
            contractors, contractor => contractor.Domain == ApiWebApplicationFactory.SecondContractorName);
        Assert.Equal(1, secondContractor.ProcurementCount);
    }

    /// <summary>
    /// Закупки контрагента возвращаются по его домену; неизвестный домен даёт пустой список.
    /// </summary>
    [Fact]
    public async Task GetContractorProcurements_ReturnsProcurementsOfContractor()
    {
        // Act
        List<ProcurementListItemDto>? procurements = await _client.GetFromJsonAsync<List<ProcurementListItemDto>>(
            $"/api/contractors/{Encode(ApiWebApplicationFactory.ContractorName)}/procurements");
        List<ProcurementListItemDto>? unknown = await _client.GetFromJsonAsync<List<ProcurementListItemDto>>(
            $"/api/contractors/{Encode("unknown-domain.local")}/procurements");

        // Assert
        Assert.NotNull(procurements);
        Assert.Equal(ApiWebApplicationFactory.ProcurementNumber, Assert.Single(procurements!).Number);

        Assert.NotNull(unknown);
        Assert.Empty(unknown!);
    }

    /// <summary>
    /// Отчёты фильтруются по номеру закупки и дате генерации.
    /// </summary>
    [Fact]
    public async Task GetReports_WithFilters_ReturnsOnlyMatchingReports()
    {
        // Arrange
        DateOnly today = DateOnly.FromDateTime(DateTime.UtcNow);
        string fromPast = today.AddDays(-1).ToString("yyyy-MM-dd");
        string fromFuture = today.AddDays(1).ToString("yyyy-MM-dd");

        // Act
        List<ReportDto>? byNumber = await _client.GetFromJsonAsync<List<ReportDto>>(
            $"/api/reports?procurementNumber={Encode(ApiWebApplicationFactory.ProcurementNumber)}");
        List<ReportDto>? unknownNumber = await _client.GetFromJsonAsync<List<ReportDto>>(
            $"/api/reports?procurementNumber={Encode(ApiWebApplicationFactory.UnknownNumber)}");
        List<ReportDto>? inRange = await _client.GetFromJsonAsync<List<ReportDto>>($"/api/reports?from={fromPast}");
        List<ReportDto>? outOfRange = await _client.GetFromJsonAsync<List<ReportDto>>($"/api/reports?from={fromFuture}");

        // Assert
        Assert.NotNull(byNumber);
        Assert.Equal(ApiWebApplicationFactory.ProcurementNumber, Assert.Single(byNumber!).ProcurementNumber);

        Assert.NotNull(unknownNumber);
        Assert.Empty(unknownNumber!);

        Assert.NotNull(inRange);
        Assert.Single(inRange!);

        Assert.NotNull(outOfRange);
        Assert.Empty(outOfRange!);
    }

    /// <summary>
    /// Ручной запуск дайджеста с датой в теле возвращает 202 и идентификатор корреляции.
    /// </summary>
    [Fact]
    public async Task PostDigestTrigger_WithDate_ReturnsAcceptedWithCorrelationIdAndDate()
    {
        // Arrange
        DateOnly date = new(2024, 12, 10);

        // Act
        HttpResponseMessage response = await _client.PostAsJsonAsync(
            "/api/digest/trigger", new DigestTriggerRequest { Date = date });

        // Assert
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);

        DigestTriggerResponse? payload = await response.Content.ReadFromJsonAsync<DigestTriggerResponse>();
        Assert.NotNull(payload);
        Assert.True(Guid.TryParse(payload!.CorrelationId, out Guid _), "CorrelationId должен быть GUID");
        Assert.Equal(date, payload.Date);
    }

    /// <summary>
    /// DLQ возвращает сообщения всех очередей и поддерживает фильтры по очереди и времени.
    /// </summary>
    [Fact]
    public async Task GetDlq_WithFilters_ReturnsOnlyMatchingMessages()
    {
        // Arrange
        string fromRecent = Uri.EscapeDataString(DateTime.UtcNow.AddHours(-2).ToString("O"));
        string toOld = Uri.EscapeDataString(DateTime.UtcNow.AddHours(-2).ToString("O"));

        // Act
        List<DlqMessageDto>? all = await _client.GetFromJsonAsync<List<DlqMessageDto>>("/api/dlq");
        List<DlqMessageDto>? byQueue = await _client.GetFromJsonAsync<List<DlqMessageDto>>(
            $"/api/dlq?queueName={Uri.EscapeDataString("email-received")}");
        List<DlqMessageDto>? byFrom = await _client.GetFromJsonAsync<List<DlqMessageDto>>($"/api/dlq?from={fromRecent}");
        List<DlqMessageDto>? byTo = await _client.GetFromJsonAsync<List<DlqMessageDto>>($"/api/dlq?to={toOld}");

        // Assert
        Assert.NotNull(all);
        Assert.Equal(2, all!.Count);

        Assert.NotNull(byQueue);
        DlqMessageDto first = Assert.Single(byQueue!);
        Assert.Equal(ApiWebApplicationFactory.DlqMessageId.ToString(), first.MessageId);
        Assert.Equal(ApiWebApplicationFactory.DlqQueueName, first.QueueName);

        Assert.NotNull(byFrom);
        Assert.Equal(ApiWebApplicationFactory.DlqMessageId.ToString(), Assert.Single(byFrom!).MessageId);

        Assert.NotNull(byTo);
        Assert.Equal(ApiWebApplicationFactory.SecondDlqMessageId.ToString(), Assert.Single(byTo!).MessageId);
    }

    /// <summary>
    /// Возврат существующего сообщения из DLQ даёт 202 и описание результата.
    /// </summary>
    [Fact]
    public async Task PostDlqRequeue_ExistingMessage_ReturnsAccepted()
    {
        // Act
        HttpResponseMessage response = await _client.PostAsync(
            $"/api/dlq/{ApiWebApplicationFactory.DlqMessageId}/requeue", content: null);

        // Assert
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);

        DlqRequeueResponse? payload = await response.Content.ReadFromJsonAsync<DlqRequeueResponse>();
        Assert.NotNull(payload);
        Assert.Equal(ApiWebApplicationFactory.DlqMessageId.ToString(), payload!.MessageId);
        Assert.Equal(ApiWebApplicationFactory.DlqQueueName, payload.SourceQueue);
        Assert.False(string.IsNullOrWhiteSpace(payload.TargetExchange));
    }

    /// <summary>
    /// Возврат несуществующего сообщения даёт 404.
    /// </summary>
    [Fact]
    public async Task PostDlqRequeue_UnknownMessage_ReturnsNotFound()
    {
        // Act
        HttpResponseMessage response = await _client.PostAsync(
            $"/api/dlq/{ApiWebApplicationFactory.UnknownDlqMessageId}/requeue", content: null);

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}


