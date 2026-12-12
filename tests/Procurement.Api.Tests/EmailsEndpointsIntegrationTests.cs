using System.Net;
using System.Net.Http.Json;
using System.Text;
using Procurement.Api.Contracts;

namespace Procurement.Api.Tests;

/// <summary>
/// Интеграционные тесты эндпоинтов писем (ТЗ §10): приём JSON-письма с публикацией события
/// в шину и список писем с фильтрацией по статусу. Хост поднимается
/// <see cref="ApiWebApplicationFactory"/> без PostgreSQL и RabbitMQ (in-memory транспорт MassTransit).
/// </summary>
[Trait("Category", "Integration")]
public sealed class EmailsEndpointsIntegrationTests : IClassFixture<ApiWebApplicationFactory>
{
    /// <summary>HTTP-клиент тестового хоста.</summary>
    private readonly HttpClient _client;

    /// <summary>
    /// Создаёт клиент тестового хоста и заполняет тестовую БД.
    /// </summary>
    /// <param name="factory">Фабрика тестового хоста (создаётся xUnit).</param>
    public EmailsEndpointsIntegrationTests(ApiWebApplicationFactory factory) =>
        _client = factory.CreateSeededClient();

    /// <summary>
    /// Приём письма возвращает 202 Accepted и идентификатор, переданный в запросе.
    /// </summary>
    [Fact]
    public async Task PostEmail_ReturnsAcceptedWithMessageId()
    {
        // Arrange
        Guid messageId = Guid.NewGuid();
        EmailIngressRequest request = new()
        {
            MessageId = messageId,
            From = "ivanov@home-domain.local",
            To = ["purchasing@home-domain.local"],
            Subject = "Объявление закупки ЗК-2024-00123",
            Body = "Просим рассмотреть предложение.",
            ReceivedAt = new DateTime(2024, 5, 20, 10, 15, 0, DateTimeKind.Utc),
            Headers = new() { { "Auto-Submitted", "no" } },
            Attachments =
            [
                new EmailAttachmentRequest
                {
                    Name = "proposal.pdf",
                    ContentType = "application/pdf",
                    Content = Encoding.UTF8.GetBytes("PDF-содержимое")
                }
            ]
        };

        // Act
        HttpResponseMessage response = await _client.PostAsJsonAsync("/api/emails", request);

        // Assert
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);

        EmailIngressResponse? payload = await response.Content.ReadFromJsonAsync<EmailIngressResponse>();
        Assert.NotNull(payload);
        Assert.Equal(messageId, payload!.MessageId);
        Assert.Equal(messageId.ToString(), payload.CorrelationId);
        Assert.Equal(request.ReceivedAt, payload.ReceivedAt);
    }

    /// <summary>
    /// Если идентификатор письма не передан, API генерирует новый.
    /// </summary>
    [Fact]
    public async Task PostEmail_WithoutMessageId_GeneratesNewId()
    {
        // Arrange
        EmailIngressRequest request = new()
        {
            From = "ivanov@home-domain.local",
            Subject = "Письмо без идентификатора"
        };

        // Act
        HttpResponseMessage response = await _client.PostAsJsonAsync("/api/emails", request);

        // Assert
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);

        EmailIngressResponse? payload = await response.Content.ReadFromJsonAsync<EmailIngressResponse>();
        Assert.NotNull(payload);
        Assert.NotEqual(Guid.Empty, payload!.MessageId);
    }

    /// <summary>
    /// Письмо без обязательных полей (отправитель, тема) отклоняется с 400.
    /// </summary>
    [Fact]
    public async Task PostEmail_WithoutRequiredFields_ReturnsBadRequest()
    {
        // Arrange
        EmailIngressRequest request = new() { From = " ", Subject = string.Empty };

        // Act
        HttpResponseMessage response = await _client.PostAsJsonAsync("/api/emails", request);

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>
    /// Фильтр по статусу возвращает только письма со статусом <c>Failed</c> (без учёта регистра).
    /// </summary>
    [Fact]
    public async Task GetEmails_WithFailedStatus_ReturnsOnlyFailedEmails()
    {
        // Act
        List<EmailListItemDto>? emails =
            await _client.GetFromJsonAsync<List<EmailListItemDto>>("/api/emails?status=failed");

        // Assert
        Assert.NotNull(emails);
        EmailListItemDto email = Assert.Single(emails!);
        Assert.Equal(ApiWebApplicationFactory.FailedEmailMessageId, email.MessageId);
        Assert.Equal("Failed", email.Status);
        Assert.Equal("Error", email.Classification);
    }

    /// <summary>
    /// Без фильтра возвращаются все письма, отсортированные по времени получения (сначала новые).
    /// </summary>
    [Fact]
    public async Task GetEmails_WithoutStatus_ReturnsAllEmails()
    {
        // Act
        List<EmailListItemDto>? emails = await _client.GetFromJsonAsync<List<EmailListItemDto>>("/api/emails");

        // Assert
        Assert.NotNull(emails);
        Assert.Equal(2, emails!.Count);
        Assert.Equal(ApiWebApplicationFactory.ProcessedEmailMessageId, emails[0].MessageId);
        Assert.Equal(ApiWebApplicationFactory.FailedEmailMessageId, emails[1].MessageId);
    }

    /// <summary>
    /// Недопустимый статус возвращает 400 с перечнем допустимых значений.
    /// </summary>
    [Fact]
    public async Task GetEmails_WithInvalidStatus_ReturnsBadRequest()
    {
        // Act
        HttpResponseMessage response = await _client.GetAsync("/api/emails?status=unknown-status");

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
