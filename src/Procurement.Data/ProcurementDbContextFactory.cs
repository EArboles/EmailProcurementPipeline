using System;
using System.IO;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;

namespace Procurement.Data;

/// <summary>
/// Фабрика для создания <see cref="ProcurementDbContext"/> во время выполнения миграций (dotnet ef).
/// Приоритет источников строки подключения: переменная окружения → appsettings.json (вверх по дереву).
/// </summary>
public class ProcurementDbContextFactory : IDesignTimeDbContextFactory<ProcurementDbContext>
{
    /// <inheritdoc />
    public ProcurementDbContext CreateDbContext(string[] args)
    {
        // 1. Сначала проверяем переменную окружения (приоритетный источник для CI и тестов).
        string? connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection");

        // 2. Если переменной нет — ищем в файлах конфигурации.
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            IConfigurationRoot configuration = BuildConfiguration();
            connectionString = configuration.GetConnectionString("DefaultConnection");
        }

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "Не найдена строка подключения 'ConnectionStrings:DefaultConnection'. " +
                "Задайте её через переменную окружения 'ConnectionStrings__DefaultConnection' " +
                "или через appsettings.json / appsettings.Development.json.");
        }

        DbContextOptions<ProcurementDbContext> options = new DbContextOptionsBuilder<ProcurementDbContext>()
            .UseNpgsql(connectionString)
            .Options;

        return new ProcurementDbContext(options);
    }

    /// <summary>
    /// Строит конфигурацию из файлов appsettings.json, поднимаясь по дереву каталогов
    /// от каталога сборки до первого каталога, где найден файл конфигурации.
    /// </summary>
    private static IConfigurationRoot BuildConfiguration()
    {
        string? directory = AppContext.BaseDirectory;

        while (!string.IsNullOrEmpty(directory))
        {
            if (File.Exists(Path.Combine(directory, "appsettings.json")) ||
                File.Exists(Path.Combine(directory, "appsettings.Development.json")))
            {
                return new ConfigurationBuilder()
                    .SetBasePath(directory)
                    .AddJsonFile("appsettings.json", optional: true)
                    .AddJsonFile("appsettings.Development.json", optional: true)
                    .AddEnvironmentVariables()
                    .Build();
            }

            directory = Directory.GetParent(directory)?.FullName;
        }

        throw new InvalidOperationException(
            "Не найден appsettings.json или appsettings.Development.json ни в каталоге сборки, ни в родительских каталогах. " +
            "Убедитесь, что вы запускаете команду dotnet ef из корня решения или из папки проекта.");
    }
}