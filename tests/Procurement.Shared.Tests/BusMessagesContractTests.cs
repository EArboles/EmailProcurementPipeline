using System.Text.Json;
using Procurement.Shared.Messages;

namespace Procurement.Shared.Tests;

/// <summary>
/// Контрактные тесты вспомогательных событий шины сообщений:
/// <see cref="AutoReplyRequired"/> (ТЗ §3.2.2, §4.4).
/// </summary>
public sealed class BusMessagesContractTests
{
    /// <summary>
    /// Опции сериализации по умолчанию (PascalCase).
    /// </summary>
    private static readonly JsonSerializerOptions DefaultOptions = new();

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
