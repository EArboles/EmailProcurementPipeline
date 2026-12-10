using System.Runtime.CompilerServices;
using MassTransit;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Procurement.Shared.Interfaces;
using Procurement.Shared.Messages;

namespace Ingestion.Worker.Tests;

/// <summary>
/// Юнит-тесты для <see cref="Worker.RunAsync"/>.
/// Шина и почтовый источник подменяются моками/заглушками, поэтому хост не запускается:
/// проверяются факт и порядок публикации, отмена чтения и проброс ошибки публикации.
/// </summary>
public sealed class WorkerTests
{
    /// <summary>
    /// Мок шины MassTransit для проверки факта и порядка публикации писем.
    /// </summary>
    private readonly Mock<IBus> _busMock = new();

    /// <summary>
    /// Создаёт тестируемый воркер с заглушкой источника писем и моком шины.
    /// </summary>
    /// <param name="mailSource">Источник входящих писем.</param>
    /// <returns>Экземпляр <see cref="Worker"/>.</returns>
    private Worker CreateWorker(IMailSource mailSource) =>
        new(NullLogger<Worker>.Instance, _busMock.Object, mailSource);

    /// <summary>
    /// Создаёт тестовое письмо с заданной темой.
    /// </summary>
    /// <param name="subject">Тема письма.</param>
    /// <returns>Событие <see cref="EmailReceived"/>.</returns>
    private static EmailReceived CreateMessage(string subject) => new()
    {
        MessageId = Guid.NewGuid(),
        OccurredAt = DateTime.UtcNow,
        From = "ivanov@home-domain.local",
        Subject = subject,
        Body = "Текст письма",
        ReceivedAt = DateTime.UtcNow
    };

    /// <summary>
    /// Все письма из источника публикуются в шину ровно один раз и в том же порядке,
    /// в котором источник их отдал.
    /// </summary>
    [Fact]
    public async Task RunAsync_SourceWithMessages_PublishesAllMessagesInOrder()
    {
        // Arrange
        List<EmailReceived> messages =
        [
            CreateMessage("Первое письмо"),
            CreateMessage("Второе письмо"),
            CreateMessage("Третье письмо")
        ];

        List<EmailReceived> published = [];
        TaskCompletionSource allPublished = new(TaskCreationOptions.RunContinuationsAsynchronously);

        _busMock
            .Setup(bus => bus.Publish(It.IsAny<EmailReceived>(), It.IsAny<CancellationToken>()))
            .Callback((EmailReceived message, CancellationToken _) =>
            {
                published.Add(message);

                if (published.Count == messages.Count)
                    allPublished.TrySetResult();
            })
            .Returns(Task.CompletedTask);

        Worker worker = CreateWorker(new StubMailSource(messages));
        using CancellationTokenSource cancellation = new();

        // Act: после исчерпания источника воркер ждёт новых писем — завершаем его отменой.
        Task runTask = worker.RunAsync(cancellation.Token);

        await allPublished.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runTask);

        // Assert
        Assert.Equal(messages, published);
        _busMock.Verify(
            bus => bus.Publish(It.IsAny<EmailReceived>(), It.IsAny<CancellationToken>()),
            Times.Exactly(messages.Count));
    }

    /// <summary>
    /// Пустой источник сразу исчерпывается, после чего воркер ждёт новых писем.
    /// Отмена на этом ожидании не перехватывается (исходная семантика) и всплывает как
    /// <see cref="OperationCanceledException"/>; публикаций при этом нет.
    /// </summary>
    [Fact]
    public async Task RunAsync_EmptySourceAndCancellation_ThrowsOperationCanceledException()
    {
        // Arrange
        Worker worker = CreateWorker(new StubMailSource([]));
        using CancellationTokenSource cancellation = new();
        await cancellation.CancelAsync();

        // Act & Assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => worker.RunAsync(cancellation.Token));

        _busMock.Verify(
            bus => bus.Publish(It.IsAny<EmailReceived>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Отмена во время чтения письма перехватывается внутри <see cref="Worker.RunAsync"/>:
    /// метод завершается без исключения и без публикации.
    /// </summary>
    [Fact]
    public async Task RunAsync_CancelledDuringReading_StopsWithoutException()
    {
        // Arrange
        StubMailSource source = new([], blockUntilCancelled: true);
        Worker worker = CreateWorker(source);
        using CancellationTokenSource cancellation = new();

        // Act
        Task runTask = worker.RunAsync(cancellation.Token);

        await source.EnumerationStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await cancellation.CancelAsync();

        // Assert: исключение не пробрасывается, публикаций нет.
        await runTask;

        _busMock.Verify(
            bus => bus.Publish(It.IsAny<EmailReceived>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Ошибка публикации не перехватывается: воркер пробрасывает исключение и не публикует
    /// последующие письма, чтобы MassTransit мог выполнить retry/DLQ (ТЗ §4.2).
    /// </summary>
    [Fact]
    public async Task RunAsync_PublishThrows_PropagatesExceptionAndStops()
    {
        // Arrange
        List<EmailReceived> messages =
        [
            CreateMessage("Первое письмо"),
            CreateMessage("Второе письмо")
        ];

        _busMock
            .Setup(bus => bus.Publish(It.IsAny<EmailReceived>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Шина недоступна"));

        Worker worker = CreateWorker(new StubMailSource(messages));
        using CancellationTokenSource cancellation = new();

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(() => worker.RunAsync(cancellation.Token));

        _busMock.Verify(
            bus => bus.Publish(It.IsAny<EmailReceived>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    /// <summary>
    /// Заглушка почтового источника: отдаёт заранее заданный список писем и, при необходимости,
    /// «зависает» после их выдачи до отмены токена (эмуляция ожидания новой почты).
    /// </summary>
    /// <param name="messages">Письма, которые нужно отдать.</param>
    /// <param name="blockUntilCancelled">Признак ожидания отмены после выдачи всех писем.</param>
    private sealed class StubMailSource(
        IReadOnlyList<EmailReceived> messages,
        bool blockUntilCancelled = false) : IMailSource
    {
        /// <summary>
        /// Сигнал о том, что перечисление писем началось (для синхронизации теста с отменой).
        /// </summary>
        public TaskCompletionSource EnumerationStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <inheritdoc />
        public async IAsyncEnumerable<EmailReceived> ReadAsync(
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            EnumerationStarted.TrySetResult();

            foreach (EmailReceived message in messages)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return message;
            }

            if (blockUntilCancelled)
                await Task.Delay(Timeout.Infinite, cancellationToken);
        }
    }
}
