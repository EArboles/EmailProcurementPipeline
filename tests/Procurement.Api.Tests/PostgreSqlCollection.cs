using Procurement.Testing;

namespace Procurement.Api.Tests;

/// <summary>
/// Определение xUnit-коллекции интеграционных тестов API на реальном PostgreSQL
/// (<see cref="PostgreSqlContainerFixture"/>): контейнер поднимается один раз на сборку,
/// а тесты внутри коллекции выполняются последовательно (общая БД и Docker-ресурс).
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class PostgreSqlCollection : ICollectionFixture<PostgreSqlContainerFixture>
{
    /// <summary>
    /// Имя коллекции, указываемое в атрибуте <see cref="CollectionAttribute"/> тестовых классов.
    /// </summary>
    public const string Name = "PostgreSql";
}
