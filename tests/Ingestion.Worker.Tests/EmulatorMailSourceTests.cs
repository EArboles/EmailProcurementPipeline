using Microsoft.Extensions.Time.Testing;
using Procurement.Shared.Messages;
using Procurement.Shared.Models;

namespace Ingestion.Worker.Tests;

/// <summary>
/// Юнит-тесты для <see cref="EmulatorMailSource"/>.
/// Проверяют состав и порядок писем, служебные заголовки, уникальность <c>MessageId</c>,
/// сквозную корреляцию и детерминизм PDF-вложений между вызовами источника.
/// Задержка между письмами задаётся нулевой, чтобы тесты выполнялись быстро.
/// </summary>
public sealed class EmulatorMailSourceTests
{
    /// <summary>
    /// Тема письма-объявления закупки.
    /// </summary>
    private const string AnnouncementSubject = "Объявление закупки ЗК-2026-00123";

    /// <summary>
    /// Тема письма-отклика контрагента.
    /// </summary>
    private const string ProposalSubject = "Re: Предложение по закупке ЗК-2026-00123";

    /// <summary>
    /// Тема письма-автоответа робота.
    /// </summary>
    private const string AutoReplySubject = "Автоответ: Re: Предложение по закупке ЗК-2026-00123";

    /// <summary>
    /// Тема письма с инструкцией маршрутизации «КИМ».
    /// </summary>
    private const string KimSubject = "Секретная закупка КИМ";

    /// <summary>
    /// Ожидаемое количество писем, генерируемых эмулятором.
    /// </summary>
    private const int ExpectedMessageCount = 5;

    /// <summary>
    /// Число писем, содержащих PDF-вложение (объявление и два отклика).
    /// </summary>
    private const int EmailsWithPdfCount = 3;

    /// <summary>
    /// Индексы писем, созданных человеком (все, кроме автоответа робота).
    /// </summary>
    private static readonly int[] HumanEmailIndexes = [0, 1, 2, 4];

    /// <summary>
    /// Создаёт эмулятор источника писем без задержки между письмами.
    /// </summary>
    /// <returns>Экземпляр <see cref="EmulatorMailSource"/>.</returns>
    private static EmulatorMailSource CreateSource() => new(TimeProvider.System, TimeSpan.Zero);

    /// <summary>
    /// Полностью вычитывает поток писем из источника без отмены.
    /// </summary>
    /// <param name="source">Источник писем.</param>
    /// <returns>Список всех писем в порядке поступления.</returns>
    private static async Task<List<EmailReceived>> ReadAllAsync(EmulatorMailSource source)
    {
        List<EmailReceived> messages = [];

        await foreach (EmailReceived message in source.ReadAsync(CancellationToken.None))
            messages.Add(message);

        return messages;
    }

    /// <summary>
    /// Источник отдаёт фиксированный набор из пяти писем в ожидаемом порядке:
    /// объявление, два отклика, автоответ и письмо с инструкцией «КИМ».
    /// </summary>
    [Fact]
    public async Task ReadAsync_DefaultSource_ReturnsFiveEmailsInFixedOrder()
    {
        // Arrange
        EmulatorMailSource source = CreateSource();

        // Act
        List<EmailReceived> messages = await ReadAllAsync(source);

        // Assert
        Assert.Equal(ExpectedMessageCount, messages.Count);
        Assert.Equal(
            [AnnouncementSubject, ProposalSubject, ProposalSubject, AutoReplySubject, KimSubject],
            messages.Select(message => message.Subject));
    }

    /// <summary>
    /// Письма-объявление и отклики содержат по одному PDF-вложению с непустым содержимым.
    /// </summary>
    [Fact]
    public async Task ReadAsync_FirstThreeEmails_ContainPdfAttachments()
    {
        // Arrange
        EmulatorMailSource source = CreateSource();

        // Act
        List<EmailReceived> messages = await ReadAllAsync(source);

        // Assert
        foreach (EmailReceived message in messages.Take(EmailsWithPdfCount))
        {
            EmailAttachment attachment = Assert.Single(message.Attachments);
            Assert.Equal("application/pdf", attachment.ContentType);
            Assert.EndsWith(".pdf", attachment.Name, StringComparison.OrdinalIgnoreCase);
            Assert.NotNull(attachment.Content);
            Assert.NotEmpty(attachment.Content!);
            Assert.Equal(attachment.Content!.Length, attachment.SizeBytes);
        }
    }

    /// <summary>
    /// Письма, созданные человеком, содержат заголовок <c>Auto-Submitted: no</c> (ТЗ §3.1.3).
    /// </summary>
    [Fact]
    public async Task ReadAsync_HumanEmails_HaveAutoSubmittedNoHeader()
    {
        // Arrange
        EmulatorMailSource source = CreateSource();

        // Act
        List<EmailReceived> messages = await ReadAllAsync(source);

        // Assert
        foreach (int index in HumanEmailIndexes)
            Assert.Equal("no", messages[index].Headers["Auto-Submitted"]);
    }

    /// <summary>
    /// Письмо-автоответ содержит заголовок <c>Auto-Submitted: auto-replied</c>,
    /// по которому Storage.Worker распознаёт робота (ТЗ §3.1.3).
    /// </summary>
    [Fact]
    public async Task ReadAsync_AutoReplyEmail_HasAutoSubmittedAutoRepliedHeader()
    {
        // Arrange
        EmulatorMailSource source = CreateSource();

        // Act
        List<EmailReceived> messages = await ReadAllAsync(source);

        // Assert
        EmailReceived autoReply = Assert.Single(messages, message => message.Subject == AutoReplySubject);
        Assert.Equal("auto-replied", autoReply.Headers["Auto-Submitted"]);
        Assert.Empty(autoReply.Attachments);
    }

    /// <summary>
    /// Все письма имеют уникальные идентификаторы, чтобы идемпотентность по <c>MessageId</c>
    /// не отбрасывала письма как дубликаты (ТЗ §4.1).
    /// </summary>
    [Fact]
    public async Task ReadAsync_AllEmails_HaveUniqueMessageIds()
    {
        // Arrange
        EmulatorMailSource source = CreateSource();

        // Act
        List<EmailReceived> messages = await ReadAllAsync(source);

        // Assert
        Assert.Equal(ExpectedMessageCount, messages.Select(message => message.MessageId).Distinct().Count());
        Assert.DoesNotContain(Guid.Empty, messages.Select(message => message.MessageId));
    }

    /// <summary>
    /// <c>CorrelationId</c> каждого письма совпадает с <c>MessageId</c> для сквозной трассировки (ТЗ §4.4).
    /// </summary>
    [Fact]
    public async Task ReadAsync_AllEmails_HaveCorrelationIdEqualToMessageId()
    {
        // Arrange
        EmulatorMailSource source = CreateSource();

        // Act
        List<EmailReceived> messages = await ReadAllAsync(source);

        // Assert
        foreach (EmailReceived message in messages)
            Assert.Equal(message.MessageId.ToString(), message.CorrelationId);
    }

    /// <summary>
    /// Повторное чтение источника даёт побайтово идентичные PDF-вложения.
    /// Создаются два <b>разных</b> экземпляра источника: тест проверяет, что статический
    /// <see cref="Lazy{T}"/>-кэш PDF общий для всех экземпляров, поэтому повторная
    /// генерация документа не выполняется и хэши не расходятся (иначе Storage.Worker
    /// создал бы дубликаты файлов). Не заменяйте два экземпляра одним — это ослабит тест.
    /// </summary>
    [Fact]
    public async Task ReadAsync_TwoEnumerablePasses_ProduceIdenticalPdfBytes()
    {
        // Act
        List<EmailReceived> firstPass = await ReadAllAsync(CreateSource());
        List<EmailReceived> secondPass = await ReadAllAsync(CreateSource());

        // Assert
        foreach (int index in Enumerable.Range(0, EmailsWithPdfCount))
        {
            byte[] firstContent = Assert.Single(firstPass[index].Attachments).Content!;
            byte[] secondContent = Assert.Single(secondPass[index].Attachments).Content!;

            Assert.Equal(firstContent, secondContent);
        }
    }

    /// <summary>
    /// Метки <c>OccurredAt</c>/<c>ReceivedAt</c> берутся из <see cref="FakeTimeProvider"/>:
    /// после сдвига времени вперёд новые письма получают уже сдвинутые метки.
    /// </summary>
    [Fact]
    public async Task ReadAsync_FakeTimeProviderAdvancedForward_UsesVirtualTimeForTimestamps()
    {
        // Arrange: «сейчас» — 15.03.2026 10:30 UTC.
        FakeTimeProvider timeProvider = new(new DateTimeOffset(2026, 3, 15, 10, 30, 0, TimeSpan.Zero));
        EmulatorMailSource source = new(timeProvider, TimeSpan.Zero);

        // Act 1: чтение по текущему виртуальному времени.
        List<EmailReceived> firstPass = await ReadAllAsync(source);
        DateTime firstNow = timeProvider.GetUtcNow().UtcDateTime;

        // Assert 1: все письма помечены виртуальным временем.
        Assert.All(firstPass, message => Assert.Equal(firstNow, message.OccurredAt));
        Assert.All(firstPass, message => Assert.Equal(firstNow, message.ReceivedAt));

        // Act 2: сдвигаем время на три дня вперёд и читаем снова.
        timeProvider.Advance(TimeSpan.FromDays(3));
        List<EmailReceived> secondPass = await ReadAllAsync(source);
        DateTime secondNow = timeProvider.GetUtcNow().UtcDateTime;

        // Assert 2: метки сдвинулись вместе с виртуальным временем.
        Assert.NotEqual(firstNow, secondNow);
        Assert.All(secondPass, message => Assert.Equal(secondNow, message.ReceivedAt));
    }

    /// <summary>
    /// При уже отменённом токене чтение прерывается <see cref="OperationCanceledException"/>
    /// и ни одного письма не отдаётся.
    /// </summary>
    [Fact]
    public async Task ReadAsync_CancelledToken_ThrowsOperationCanceledException()
    {
        // Arrange
        using CancellationTokenSource cancellation = new();
        await cancellation.CancelAsync();

        // Act
        async Task ReadWithCancellationAsync()
        {
            await foreach (EmailReceived _ in CreateSource().ReadAsync(cancellation.Token))
            {
            }
        }

        // Assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(ReadWithCancellationAsync);
    }

    /// <summary>
    /// Параметр <c>messageCount</c> задаёт длину потока: источник отдаёт ровно столько писем,
    /// повторяя шаблонный набор циклами. Именно это используется в нагрузочном тесте на 500 писем.
    /// </summary>
    /// <param name="messageCount">Запрошенное количество писем.</param>
    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(500)]
    public async Task ReadAsync_CustomMessageCount_ReturnsRequestedNumberOfEmails(int messageCount)
    {
        // Arrange
        string[] templateSubjects =
            [AnnouncementSubject, ProposalSubject, ProposalSubject, AutoReplySubject, KimSubject];
        EmulatorMailSource source = new(TimeProvider.System, TimeSpan.Zero, messageCount);

        // Act
        List<EmailReceived> messages = await ReadAllAsync(source);

        // Assert: длина потока и уникальность идентификаторов (иначе идемпотентность отбросит письма).
        Assert.Equal(messageCount, messages.Count);
        Assert.Equal(messageCount, messages.Select(message => message.MessageId).Distinct().Count());

        // Assert: шаблонный цикл повторяется, поэтому типы писем распределены по шаблону.
        for (int index = 0; index < messageCount; index++)
            Assert.Equal(templateSubjects[index % ExpectedMessageCount], messages[index].Subject);
    }

    /// <summary>
    /// Неположительное количество писем — ошибка конфигурации: источник не должен
    /// молча отдавать пустой поток (это маскировало бы сломанный нагрузочный тест).
    /// </summary>
    /// <param name="messageCount">Некорректное количество писем.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Constructor_NonPositiveMessageCount_ThrowsArgumentOutOfRangeException(int messageCount)
    {
        // Act & Assert
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new EmulatorMailSource(TimeProvider.System, TimeSpan.Zero, messageCount));
    }
}

