using Procurement.Testing;

namespace Procurement.Data.Tests;

/// <summary>
/// Определение xUnit-коллекции «глобального состояния»: интеграционные тесты используют
/// один контейнер PostgreSQL (<see cref="PostgreSqlContainerFixture"/>), а тесты фабрики контекста
/// (<see cref="Factory.ProcurementDbContextFactoryTests"/>) дополнительно меняют состояние процесса —
/// переменные окружения и текущий каталог.
/// <para>
/// <c>DisableParallelization = true</c> обязателен: отключение параллелизма действует только внутри коллекции,
/// поэтому все тесты, зависящие от глобального состояния (переменные окружения, текущий каталог, Docker),
/// должны входить в одну коллекцию — иначе <c>Directory.SetCurrentDirectory</c> и
/// <c>Environment.SetEnvironmentVariable</c> из тестов фабрики могут повлиять на интеграционные тесты
/// (например, на чтение <c>appsettings.json</c>).
/// Существующие интеграционные тесты остаются в этой же коллекции — меняется только режим выполнения
/// на последовательный, что при их количестве несущественно.
/// </para>
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class PostgreSqlCollection : ICollectionFixture<PostgreSqlContainerFixture>
{
    /// <summary>
    /// Имя коллекции, указываемое в атрибуте <see cref="CollectionAttribute"/> тестовых классов.
    /// </summary>
    public const string Name = "PostgreSql";
}
