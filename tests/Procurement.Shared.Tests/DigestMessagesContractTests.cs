using System.Text.Json;
using Procurement.Shared.Messages;

namespace Procurement.Shared.Tests;

/// <summary>
/// Контрактные тесты событий ежедневного дайджеста:
/// <see cref="DigestReady"/> (ТЗ §3.3.2, §3.3.3) и <see cref="DigestTriggerRequested"/> (ТЗ §10).
/// </summary>
public sealed class DigestMessagesContractTests
{
    /// <summary>
    /// Опции сериализации по умолчанию (PascalCase) — базовый формат контрактов.
    /// </summary>
    private static readonly JsonSerializerOptions DefaultOptions = new();

    /// <summary>
    /// Полный цикл сериализации/десериализации <see cref="DigestReady"/> сохраняет все поля,
    /// а дата дайджеста передаётся в формате ISO (<c>yyyy-MM-dd</c>).
    /// </summary>
    [Fact]
    public void RoundTrip_DigestReady_RestoresAllFields()
    {
        // Arrange
        DigestReady original = new()
        {
            DigestPath = @"C:\Data\Procurement\digests\2024-12-10.pdf",
            DigestDate = new DateOnly(2024, 12, 10),
            Recipients = ["ivanov@home-domain.local", "petrova@home-domain.local"],
            Subject = "Дайджест закупок за 10.12.2024",
            Body = "Уважаемые коллеги, за 10.12.2024 были завершены 2 торгов.",
            OccurredAt = new DateTime(2024, 12, 10, 18, 30, 0, DateTimeKind.Utc),
            CorrelationId = "digest-2024-12-10"
        };

        // Act
        string json = JsonSerializer.Serialize(original, DefaultOptions);
        DigestReady restored = JsonSerializer.Deserialize<DigestReady>(json, DefaultOptions)!;

        // Assert
        Assert.Contains("\"DigestDate\":\"2024-12-10\"", json);
        Assert.Equal(original.DigestPath, restored.DigestPath);
        Assert.Equal(original.DigestDate, restored.DigestDate);
        Assert.Equal(original.Recipients, restored.Recipients);
        Assert.Equal(original.Subject, restored.Subject);
        Assert.Equal(original.Body, restored.Body);
        Assert.Equal(original.OccurredAt, restored.OccurredAt);
        Assert.Equal(original.CorrelationId, restored.CorrelationId);
    }

    /// <summary>
    /// Полный цикл сериализации/десериализации <see cref="DigestTriggerRequested"/> сохраняет
    /// время запроса, идентификатор корреляции и инициатора (ТЗ §10).
    /// </summary>
    [Fact]
    public void RoundTrip_DigestTriggerRequested_RestoresAllFields()
    {
        // Arrange
        DigestTriggerRequested original = new()
        {
            RequestedAt = new DateTime(2024, 12, 10, 18, 31, 0, DateTimeKind.Utc),
            CorrelationId = "5f0c9a52-6d47-4e0b-9a3e-5b0c7d1e2f43",
            RequestedBy = "api"
        };

        // Act
        string json = JsonSerializer.Serialize(original, DefaultOptions);
        DigestTriggerRequested restored = JsonSerializer.Deserialize<DigestTriggerRequested>(json, DefaultOptions)!;

        // Assert
        Assert.Equal(original.RequestedAt, restored.RequestedAt);
        Assert.Equal(original.CorrelationId, restored.CorrelationId);
        Assert.Equal(original.RequestedBy, restored.RequestedBy);
    }

    /// <summary>
    /// Поле <c>RequestedBy</c> опционально: запрос без инициатора восстанавливается с <c>null</c>.
    /// </summary>
    [Fact]
    public void Deserialize_DigestTriggerRequestedWithoutRequestedBy_LeavesRequestedByNull()
    {
        // Arrange
        const string json = """
        {
          "RequestedAt": "2024-12-10T18:31:00Z",
          "CorrelationId": "5f0c9a52-6d47-4e0b-9a3e-5b0c7d1e2f43"
        }
        """;

        // Act
        DigestTriggerRequested message = JsonSerializer.Deserialize<DigestTriggerRequested>(json, DefaultOptions)!;

        // Assert
        Assert.Null(message.RequestedBy);
        Assert.Equal("5f0c9a52-6d47-4e0b-9a3e-5b0c7d1e2f43", message.CorrelationId);
    }

    /// <summary>
    /// Пустой JSON не оставляет коллекцию получателей <c>null</c>: инициализируется пустым списком.
    /// </summary>
    [Fact]
    public void Deserialize_EmptyDigestReady_InitializesRecipients()
    {
        // Act
        DigestReady message = JsonSerializer.Deserialize<DigestReady>("{}", DefaultOptions)!;

        // Assert
        Assert.Empty(message.Recipients);
        Assert.Equal(string.Empty, message.DigestPath);
        Assert.Equal(default, message.DigestDate);
    }
}
