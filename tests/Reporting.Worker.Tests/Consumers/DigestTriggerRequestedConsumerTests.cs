using MassTransit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Procurement.Shared.Messages;
using Reporting.Worker.Consumers;
using Reporting.Worker.Services;

namespace Reporting.Worker.Tests.Consumers;

/// <summary>
/// Юнит-тесты <see cref="DigestTriggerRequestedConsumer"/>: команда ручного запуска дайджеста
/// из API должна вызывать <see cref="IDigestService"/> (ТЗ §10).
/// </summary>
public sealed class DigestTriggerRequestedConsumerTests
{
    /// <summary>
    /// Создаёт консьюмер с реальной фабрикой областей видимости DI и моком сервиса дайджеста.
    /// </summary>
    /// <param name="provider">Провайдер DI, содержащий мок <see cref="IDigestService"/>.</param>
    /// <returns>Экземпляр консьюмера.</returns>
    private static DigestTriggerRequestedConsumer CreateConsumer(ServiceProvider provider) =>
        new(
            provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<DigestTriggerRequestedConsumer>.Instance);

    /// <summary>
    /// Создаёт провайдер DI, в котором <see cref="IDigestService"/> заменён моком.
    /// </summary>
    /// <param name="digestServiceMock">Мок сервиса дайджеста.</param>
    /// <returns>Провайдер DI.</returns>
    private static ServiceProvider CreateProvider(Mock<IDigestService> digestServiceMock)
    {
        ServiceCollection services = new();
        services.AddScoped(_ => digestServiceMock.Object);

        return services.BuildServiceProvider();
    }

    /// <summary>
    /// Создаёт контекст обработки команды <see cref="DigestTriggerRequested"/>.
    /// </summary>
    /// <param name="requestedBy">Инициатор запуска.</param>
    /// <returns>Мок контекста MassTransit.</returns>
    private static Mock<ConsumeContext<DigestTriggerRequested>> CreateContext(string? requestedBy = "api")
    {
        Mock<ConsumeContext<DigestTriggerRequested>> contextMock = new();
        contextMock.SetupGet(context => context.Message).Returns(new DigestTriggerRequested
        {
            RequestedAt = new DateTime(2024, 12, 10, 18, 31, 0, DateTimeKind.Utc),
            CorrelationId = "5f0c9a52-6d47-4e0b-9a3e-5b0c7d1e2f43",
            RequestedBy = requestedBy
        });

        return contextMock;
    }

    /// <summary>
    /// Получение команды вызывает <see cref="IDigestService.RunAsync"/> ровно один раз.
    /// </summary>
    [Fact]
    public async Task Consume_TriggerRequested_CallsDigestServiceRunAsync()
    {
        // Arrange
        Mock<IDigestService> digestServiceMock = new();
        digestServiceMock
            .Setup(service => service.RunAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync((string?)null);

        using ServiceProvider provider = CreateProvider(digestServiceMock);
        DigestTriggerRequestedConsumer consumer = CreateConsumer(provider);

        // Act
        await consumer.Consume(CreateContext().Object);

        // Assert
        digestServiceMock.Verify(service => service.RunAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>
    /// В сервис передаётся токен отмены из контекста обработки сообщения.
    /// </summary>
    [Fact]
    public async Task Consume_TriggerRequested_PassesCancellationTokenFromContext()
    {
        // Arrange
        using CancellationTokenSource cancellationTokenSource = new();
        CancellationToken expectedToken = cancellationTokenSource.Token;

        Mock<IDigestService> digestServiceMock = new();
        digestServiceMock
            .Setup(service => service.RunAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync((string?)null);

        using ServiceProvider provider = CreateProvider(digestServiceMock);
        DigestTriggerRequestedConsumer consumer = CreateConsumer(provider);

        Mock<ConsumeContext<DigestTriggerRequested>> contextMock = CreateContext();
        contextMock.SetupGet(context => context.CancellationToken).Returns(expectedToken);

        // Act
        await consumer.Consume(contextMock.Object);

        // Assert
        digestServiceMock.Verify(service => service.RunAsync(expectedToken), Times.Once);
    }
}
