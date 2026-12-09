using Procurement.Testing;

namespace Reporting.Worker.Tests;

/// <summary>
/// Определение xUnit-коллекции интеграционных тестов Reporting.Worker:
/// все тесты коллекции используют один контейнер PostgreSQL и выполняются последовательно.
/// </summary>
[CollectionDefinition(Name)]
public sealed class PostgreSqlCollection : ICollectionFixture<PostgreSqlContainerFixture>
{
    /// <summary>
    /// Имя коллекции, указываемое в атрибуте <see cref="CollectionAttribute"/> тестовых классов.
    /// </summary>
    public const string Name = "PostgreSql";
}
