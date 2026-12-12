using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Procurement.Api.Services;
using Procurement.Data;

namespace Procurement.Api.Tests;

/// <summary>
/// Фабрика тестового хоста <c>Procurement.Api</c> на реальном PostgreSQL (Testcontainers):
/// в отличие от <see cref="ApiWebApplicationFactory"/> не подменяет провайдер БД на InMemory,
/// поэтому проверяется трансляция LINQ-запросов в SQL и поведение на настоящей СУБД.
/// </summary>
/// <param name="connectionString">Строка подключения к контейнеру PostgreSQL.</param>
public sealed class PostgresApiWebApplicationFactory(string connectionString) : WebApplicationFactory<Program>
{
    /// <inheritdoc />
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");

        // Пустой хост → in-memory транспорт MassTransit: брокер RabbitMQ в тестах не требуется.
        builder.UseSetting("RabbitMq:Host", string.Empty);
        builder.UseSetting("ConnectionStrings:DefaultConnection", connectionString);

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<DbContextOptions>();
            services.RemoveAll<DbContextOptions<ProcurementDbContext>>();
            services.RemoveAll<ProcurementDbContext>();

            services.AddDbContext<ProcurementDbContext>(options => options.UseNpgsql(connectionString));

            // DLQ-клиент — фейк: тесты не обращаются к RabbitMQ Management API.
            services.RemoveAll<IDlqClient>();
            services.AddSingleton<IDlqClient>(new FakeDlqClient());
        });
    }
}
