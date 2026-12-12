using System.Text.Json;
using Procurement.Shared.Messages;

namespace Procurement.Shared.Tests;

/// <summary>
/// Контрактные тесты вспомогательных событий шины сообщений:
/// <see cref="ProcurementAnnounced"/> (ТЗ §5.2, §3.2.1) и <see cref="AutoReplyRequired"/> (ТЗ §3.2.2).
/// </summary>
public sealed class BusMessagesContractTests
{
    /// <summary>
    /// Опции сериализации по умолчанию (PascalCase).
    /// </summary>
    private static readonly JsonSerializerOptions DefaultOptions = new();

    /// <summary>
    /// Срок подачи заявок в событии <see cref="ProcurementAnnounced"/> передаётся как дата без времени
    /// в формате ISO (<c>yyyy-MM-dd</c>) и восстанавливается без потерь (ТЗ §3.2.1).
    /// </summary>
    [Fact]
    public void Serialize_ProcurementAnnounced_WritesDeadlineAsDateOnly()
    {
        // Arrange
        ProcurementAnnounced announced = new()
        {
            ProcurementNumber = "ЗК-2024-00123",
            Deadline = new DateOnly(2024, 12, 1),
            OccurredAt = new DateTime(2024, 5, 20, 10, 15, 0, DateTimeKind.Utc),
            CorrelationId = "a1b2c3d4-0000-0000-0000-000000000001"
        };

        // Act
        string json = JsonSerializer.Serialize(announced, DefaultOptions);
        ProcurementAnnounced restored = JsonSerializer.Deserialize<ProcurementAnnounced>(json, DefaultOptions)!;

        // Assert
        Assert.Contains("\"Deadline\":\"2024-12-01\"", json);
        Assert.Equal(new DateOnly(2024, 12, 1), restored.Deadline);
        Assert.Equal(announced.ProcurementNumber, restored.ProcurementNumber);
        Assert.Equal(announced.OccurredAt, restored.OccurredAt);
        Assert.Equal(announced.CorrelationId, restored.CorrelationId);
    }

    /// <summary>
    /// Отсутствующий срок подачи заявок допускается контрактом
    /// (срок мог не извлекаться из документации) и остаётся <c>null</c>.
    /// </summary>
    [Fact]
    public void Deserialize_ProcurementAnnouncedWithoutDeadline_LeavesDeadlineNull()
    {
        // Arrange
        const string json = """
        {
          "ProcurementNumber": "ЗК-2024-00123",
          "OccurredAt": "2024-05-20T10:15:00Z",
          "CorrelationId": "a1b2c3d4-0000-0000-0000-000000000001"
        }
        """;

        // Act
        ProcurementAnnounced announced = JsonSerializer.Deserialize<ProcurementAnnounced>(json, DefaultOptions)!;

        // Assert
        Assert.Null(announced.Deadline);
        Assert.Equal("ЗК-2024-00123", announced.ProcurementNumber);
    }

    /// <summary>
    /// Событие <see cref="AutoReplyRequired"/> сохраняет идентификатор письма, адрес получателя,
    /// причину автоответа, время создания и идентификатор корреляции при полном цикле
    /// сериализации (ТЗ §3.2.2, §4.4).
    /// </summary>
    [Fact]
    public void RoundTrip_AutoReplyRequired_RestoresAllFields()
    {
        // Arrange
        AutoReplyRequired original = new()
        {
            MessageId = Guid.NewGuid(),
            RecipientEmail = "contractor@romashka.ru",
            Reason = "Срок истек",
            OccurredAt = new DateTime(2024, 5, 20, 10, 15, 0, DateTimeKind.Utc),
            CorrelationId = "a1b2c3d4-0000-0000-0000-000000000002"
        };

        // Act
        string json = JsonSerializer.Serialize(original, DefaultOptions);
        AutoReplyRequired restored = JsonSerializer.Deserialize<AutoReplyRequired>(json, DefaultOptions)!;

        // Assert
        Assert.Equal(original.MessageId, restored.MessageId);
        Assert.Equal(original.RecipientEmail, restored.RecipientEmail);
        Assert.Equal(original.Reason, restored.Reason);
        Assert.Equal(original.OccurredAt, restored.OccurredAt);
        Assert.Equal(original.CorrelationId, restored.CorrelationId);
    }

    /// <summary>
    /// Если <see cref="AutoReplyRequired.CorrelationId"/> не задан явно, он совпадает
    /// с <see cref="AutoReplyRequired.MessageId"/> (ТЗ §4.4).
    /// </summary>
    [Fact]
    public void AutoReplyRequired_WithoutCorrelationId_UsesMessageId()
    {
        // Arrange
        Guid messageId = Guid.NewGuid();

        // Act
        AutoReplyRequired message = new()
        {
            MessageId = messageId,
            RecipientEmail = "contractor@romashka.ru",
            Reason = "Закупка не найдена"
        };

        // Assert
        Assert.Equal(messageId.ToString(), message.CorrelationId);
    }
}
