using System.Text;
using System.Text.Json;

using Procurement.Shared.Messages;
using Procurement.Shared.Models;

namespace Procurement.Shared.Tests;

/// <summary>
/// Контрактные тесты события <see cref="EmailReceived"/> (ТЗ §5.1, §5.2):
/// JSON-сериализация полного письма, вложений (base64), заголовков
/// и fallback идентификатора корреляции на <c>MessageId</c> (ТЗ §4.4).
/// </summary>
public sealed class EmailReceivedContractTests
{
    /// <summary>
    /// Опции сериализации по умолчанию (PascalCase) — базовый формат контрактов.
    /// </summary>
    private static readonly JsonSerializerOptions DefaultOptions = new();

    /// <summary>
    /// Опции сериализации web-стиля (camelCase) — формат, применяемый транспортом сообщений.
    /// </summary>
    private static readonly JsonSerializerOptions WebOptions = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Создаёт тестовое событие с заполненными полями и одним вложением.
    /// </summary>
    /// <param name="correlationId">Явно заданный идентификатор корреляции (может быть <c>null</c>).</param>
    /// <returns>Событие <see cref="EmailReceived"/>.</returns>
    private static EmailReceived CreateMessage(string? correlationId = null)
    {
        byte[] content = Encoding.UTF8.GetBytes("содержимое PDF");

        return new EmailReceived
        {
            MessageId = Guid.Parse("a1b2c3d4-0000-0000-0000-000000000001"),
            OccurredAt = new DateTime(2024, 5, 20, 10, 15, 0, DateTimeKind.Utc),
            CorrelationId = correlationId!,
            From = "contractor@example.com",
            To = ["procurement@home-domain.local"],
            Cc = ["observer@home-domain.local"],
            Bcc = ["hidden@home-domain.local"],
            Subject = "Предложение по закупке ЗК-2024-00123",
            Body = "Текст письма",
            ReceivedAt = new DateTime(2024, 5, 20, 10, 14, 0, DateTimeKind.Utc),
            Headers = new Dictionary<string, string>
            {
                ["Auto-Submitted"] = "no",
                ["X-Autoreply"] = "null"
            },
            Attachments =
            [
                new EmailAttachment
                {
                    Name = "proposal.pdf",
                    ContentType = "application/pdf",
                    SizeBytes = content.Length,
                    Content = content
                }
            ]
        };
    }

    /// <summary>
    /// Сериализация письма содержит все ключевые поля, а содержимое вложения кодируется строкой base64 (ТЗ §5.1).
    /// </summary>
    [Fact]
    public void Serialize_EmailReceived_ContainsAllFieldsAndBase64Attachment()
    {
        // Arrange
        EmailReceived message = CreateMessage();
        byte[] attachmentContent = message.Attachments[0].Content;

        // Act
        string json = JsonSerializer.Serialize(message, DefaultOptions);

        // Assert
        Assert.Contains("\"MessageId\":\"a1b2c3d4-0000-0000-0000-000000000001\"", json);
        Assert.Contains("\"From\":\"contractor@example.com\"", json);

        // Кириллица в JSON по умолчанию экранируется (\uXXXX), поэтому проверяем
        // структуру поля и ASCII-часть значения.
        Assert.Contains("\"Subject\":\"", json);
        Assert.Contains("2024-00123", json);

        Assert.Contains("\"Auto-Submitted\":\"no\"", json);
        Assert.Contains("\"Name\":\"proposal.pdf\"", json);

        // Вложение сериализуется строкой base64, а не массивом чисел.
        Assert.Contains(Convert.ToBase64String(attachmentContent), json);
        Assert.DoesNotContain("\"Content\":[", json);
    }

    /// <summary>
    /// Полный цикл сериализации/десериализации сохраняет все поля письма без потерь.
    /// </summary>
    [Fact]
    public void RoundTrip_EmailReceived_RestoresAllFields()
    {
        // Arrange
        EmailReceived original = CreateMessage();

        // Act
        string json = JsonSerializer.Serialize(original, DefaultOptions);
        EmailReceived restored = JsonSerializer.Deserialize<EmailReceived>(json, DefaultOptions)!;

        // Assert
        Assert.Equal(original.MessageId, restored.MessageId);
        Assert.Equal(original.OccurredAt, restored.OccurredAt);
        Assert.Equal(original.ReceivedAt, restored.ReceivedAt);
        Assert.Equal(original.From, restored.From);
        Assert.Equal(original.Subject, restored.Subject);
        Assert.Equal(original.Body, restored.Body);
        Assert.Equal(original.To, restored.To);
        Assert.Equal(original.Cc, restored.Cc);
        Assert.Equal(original.Bcc, restored.Bcc);
        Assert.Equal(original.Headers, restored.Headers);

        EmailAttachment attachment = Assert.Single(restored.Attachments);
        Assert.Equal("proposal.pdf", attachment.Name);
        Assert.Equal("application/pdf", attachment.ContentType);
        Assert.Equal(original.Attachments[0].SizeBytes, attachment.SizeBytes);
        Assert.Equal(original.Attachments[0].Content, attachment.Content);
    }

    /// <summary>
    /// Если <c>CorrelationId</c> не задан, он совпадает с <c>MessageId</c> (ТЗ §4.4, §5.2).
    /// </summary>
    [Fact]
    public void CorrelationId_NotSpecified_FallsBackToMessageId()
    {
        // Arrange
        Guid messageId = Guid.NewGuid();

        // Act
        EmailReceived message = new() { MessageId = messageId };

        // Assert
        Assert.Equal(messageId.ToString(), message.CorrelationId);
    }

    /// <summary>
    /// Явно заданный <c>CorrelationId</c> не перекрывается значением <c>MessageId</c>.
    /// </summary>
    [Fact]
    public void CorrelationId_ExplicitlySpecified_IsPreserved()
    {
        // Arrange
        EmailReceived message = CreateMessage("ЗК-2024-00123");

        // Act
        string json = JsonSerializer.Serialize(message, DefaultOptions);
        EmailReceived restored = JsonSerializer.Deserialize<EmailReceived>(json, DefaultOptions)!;

        // Assert
        Assert.Equal("ЗК-2024-00123", message.CorrelationId);
        Assert.Equal("ЗК-2024-00123", restored.CorrelationId);
    }

    /// <summary>
    /// JSON без поля <c>CorrelationId</c> (совместимость со старыми публикаторами)
    /// восстанавливается с fallback на <c>MessageId</c>.
    /// </summary>
    [Fact]
    public void Deserialize_JsonWithoutCorrelationId_FallsBackToMessageId()
    {
        // Arrange
        const string json = """
        {
          "MessageId": "a1b2c3d4-0000-0000-0000-000000000001",
          "From": "contractor@example.com",
          "Subject": "Предложение",
          "ReceivedAt": "2024-05-20T10:14:00Z",
          "To": [],
          "Cc": [],
          "Bcc": [],
          "Headers": {},
          "Attachments": []
        }
        """;

        // Act
        EmailReceived message = JsonSerializer.Deserialize<EmailReceived>(json, DefaultOptions)!;

        // Assert
        Assert.Equal("a1b2c3d4-0000-0000-0000-000000000001", message.CorrelationId);
    }

    /// <summary>
    /// Письмо читается из JSON в camelCase (формат транспорта сообщений),
    /// включая вложение и заголовки.
    /// </summary>
    [Fact]
    public void Deserialize_CamelCaseJson_RestoresMessage()
    {
        // Arrange
        string json = JsonSerializer.Serialize(CreateMessage(), WebOptions);

        // Act
        EmailReceived message = JsonSerializer.Deserialize<EmailReceived>(json, WebOptions)!;

        // Assert
        Assert.Equal("contractor@example.com", message.From);
        Assert.Equal("no", message.Headers["Auto-Submitted"]);
        Assert.Single(message.Attachments);
        Assert.Equal("proposal.pdf", message.Attachments[0].Name);
        Assert.Equal(Guid.Parse("a1b2c3d4-0000-0000-0000-000000000001").ToString(), message.CorrelationId);
    }

    /// <summary>
    /// Пустой JSON не оставляет коллекции письма в состоянии <c>null</c>:
    /// списки получателей, заголовки и вложения инициализируются пустыми значениями.
    /// </summary>
    [Fact]
    public void Deserialize_EmptyJson_InitializesCollections()
    {
        // Act
        EmailReceived message = JsonSerializer.Deserialize<EmailReceived>("{}", DefaultOptions)!;

        // Assert
        Assert.Empty(message.To);
        Assert.Empty(message.Cc);
        Assert.Empty(message.Bcc);
        Assert.Empty(message.Headers);
        Assert.Empty(message.Attachments);
        Assert.Equal(Guid.Empty.ToString(), message.CorrelationId);
    }

}
