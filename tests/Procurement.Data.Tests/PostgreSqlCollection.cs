using Procurement.Testing;

namespace Procurement.Data.Tests;

/// <summary>
/// Определение xUnit-коллекции интеграционных тестов: все тесты коллекции используют
/// один контейнер PostgreSQL (<see cref="PostgreSqlContainerFixture"/>) и выполняются последовательно.
/// </summary>
[CollectionDefinition(Name)]
public sealed class PostgreSqlCollection : ICollectionFixture<PostgreSqlContainerFixture>
{
    /// <summary>
    /// Имя коллекции, указываемое в атрибуте <see cref="CollectionAttribute"/> тестовых классов.
    /// </summary>
    public const string Name = "PostgreSql";
}
