using Microsoft.Extensions.DependencyInjection;
using Moq;
using Quartz;
using Reporting.Worker.Jobs;
using Reporting.Worker.Services;

namespace Reporting.Worker.Tests.Jobs;

/// <summary>
/// Юнит-тесты <see cref="DigestJob"/>: тонкая обёртка Quartz должна вызывать
/// <see cref="IDigestService"/> из отдельной области видимости DI (ТЗ §3.3.2).
/// </summary>
public sealed class DigestJobTests
{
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
    /// Запуск задачи вызывает <see cref="IDigestService.RunAsync"/> ровно один раз.
    /// </summary>
    [Fact]
    public async Task Execute_ValidContext_CallsDigestServiceRunAsync()
    {
        // Arrange
        Mock<IDigestService> digestServiceMock = new();
        digestServiceMock
            .Setup(service => service.RunAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync((string?)null);

        using ServiceProvider provider = CreateProvider(digestServiceMock);

        DigestJob job = new(provider.GetRequiredService<IServiceScopeFactory>());

        Mock<IJobExecutionContext> contextMock = new();
        contextMock.SetupGet(context => context.CancellationToken).Returns(CancellationToken.None);

        // Act
        await job.Execute(contextMock.Object);

        // Assert
        digestServiceMock.Verify(service => service.RunAsync(It.IsAny<CancellationToken>()), Times.Once);
    }
}
