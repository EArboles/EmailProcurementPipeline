using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi.Models;
using Procurement.Api.Contracts;
using Procurement.Data;
using Procurement.Data.Entities;
using Procurement.Shared.Configuration;
using Procurement.Shared.Messages;
using Serilog;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

// Структурированное логирование (ТЗ §4.4): CorrelationId из LogContext попадает в каждую строку.
builder.Services.AddSerilog(lc => lc
    .MinimumLevel.Information()
    .Enrich.FromLogContext()
    .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {CorrelationId} {Message:lj}{NewLine}{Exception}")
);

// Swagger/OpenAPI (ТЗ §2, §10): XML-комментарии на русском включаются в описание.
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "Procurement API",
        Version = "v1",
        Description = "API системы автоматической обработки почты отдела закупок."
    });

    string xmlPath = Path.Combine(AppContext.BaseDirectory, $"{typeof(Program).Assembly.GetName().Name}.xml");

    if (File.Exists(xmlPath))
        options.IncludeXmlComments(xmlPath, includeControllerXmlComments: true);
});

// Контекст БД (ТЗ §8): используется эндпоинтами просмотра и health-check.
string connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("Секция 'ConnectionStrings' не найдена в конфигурации.");

builder.Services.AddDbContext<ProcurementDbContext>(options => options.UseNpgsql(connectionString));

// Health-check: проверка доступности БД (AddDbContextCheck вызывает CanConnectAsync).
builder.Services.AddHealthChecks().AddDbContextCheck<ProcurementDbContext>("database");

// Шина сообщений (ТЗ §10): публикация DigestTriggerRequested для Reporting.Worker.
// In-memory транспорт включается только когда RabbitMq:Host пуст (интеграционные тесты API);
// иначе используется RabbitMQ. Учётные данные брокера задаются через User Secrets:
//   dotnet user-secrets set "RabbitMq:Username" "<логин>" --project src/Procurement.Api
//   dotnet user-secrets set "RabbitMq:Password" "<пароль>" --project src/Procurement.Api
RabbitMqSettings rabbitSettings = builder.Configuration
    .GetSection("RabbitMq")
    .Get<RabbitMqSettings>() ?? new RabbitMqSettings();

builder.Services.AddMassTransit(x =>
{
    if (string.IsNullOrWhiteSpace(rabbitSettings.Host))
    {
        x.UsingInMemory((context, cfg) => cfg.ConfigureEndpoints(context));
        return;
    }

    x.UsingRabbitMq((context, cfg) =>
    {
        cfg.Host(rabbitSettings.Host, "/", host =>
        {
            host.Username(rabbitSettings.Username);
            host.Password(rabbitSettings.Password);
        });

        // Политика Retry (ТЗ §4.2): 3 попытки с экспоненциальным backoff.
        cfg.UseMessageRetry(retry =>
            retry.Exponential(3, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(5)));

        cfg.ConfigureEndpoints(context);
    });
});

WebApplication app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

// Health-check (ТЗ §10).
app.MapHealthChecks("/health");

// Список закупок (ТЗ §10).
app.MapGet("/api/procurements",
        async (ProcurementDbContext dbContext, CancellationToken cancellationToken) =>
        {
            List<ProcurementListItemDto> procurements = await dbContext.Procurements
                .AsNoTracking()
                .OrderByDescending(procurement => procurement.CreatedAt)
                .Select(procurement => new ProcurementListItemDto
                {
                    Id = procurement.Id,
                    Number = procurement.Number,
                    Type = procurement.Type,
                    Responsible = procurement.Responsible,
                    Deadline = procurement.Deadline,
                    State = procurement.State,
                    CreatedAt = procurement.CreatedAt,
                    UpdatedAt = procurement.UpdatedAt
                })
                .ToListAsync(cancellationToken);

            return Results.Ok(procurements);
        })
    .WithName("GetProcurements")
    .WithSummary("Список закупок")
    .WithOpenApi();

// Детали закупки по номеру (ТЗ §10). Номер может содержать кириллицу и дефисы,
// поэтому сравнивается как строка маршрута без дополнительной нормализации.
app.MapGet("/api/procurements/{number}",
        async (string number, ProcurementDbContext dbContext, CancellationToken cancellationToken) =>
        {
            ProcurementEntity? procurement = await dbContext.Procurements
                .AsNoTracking()
                .FirstOrDefaultAsync(entity => entity.Number == number, cancellationToken);

            if (procurement is null)
                return Results.NotFound();

            // Уникальные контрагенты: вложения объявления (Contractor == null) не учитываются.
            var attachments = await dbContext.Attachments
                .AsNoTracking()
                .Where(attachment => attachment.ProcurementId == procurement.Id && attachment.Contractor != null)
                .Select(attachment => new { attachment.Contractor, attachment.SavedAt })
                .ToListAsync(cancellationToken);

            List<ContractorDto> contractors = attachments
                .Where(attachment => !string.IsNullOrWhiteSpace(attachment.Contractor))
                .GroupBy(attachment => attachment.Contractor!.Trim(), StringComparer.OrdinalIgnoreCase)
                .Select(group => new ContractorDto
                {
                    Name = group.Key,
                    FirstSubmittedAt = group.Min(attachment => attachment.SavedAt)
                })
                .OrderBy(contractor => contractor.FirstSubmittedAt)
                .ThenBy(contractor => contractor.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            return Results.Ok(new ProcurementDetailsDto
            {
                Id = procurement.Id,
                Number = procurement.Number,
                Type = procurement.Type,
                Responsible = procurement.Responsible,
                Deadline = procurement.Deadline,
                State = procurement.State,
                CreatedAt = procurement.CreatedAt,
                UpdatedAt = procurement.UpdatedAt,
                Contractors = contractors
            });
        })
    .WithName("GetProcurementByNumber")
    .WithSummary("Детали закупки по номеру")
    .WithOpenApi();

// Список сформированных отчётов (ТЗ §10).
app.MapGet("/api/reports",
        async (ProcurementDbContext dbContext, CancellationToken cancellationToken) =>
        {
            List<ReportDto> reports = await dbContext.Reports
                .AsNoTracking()
                .OrderByDescending(report => report.GeneratedAt)
                .Select(report => new ReportDto
                {
                    Id = report.Id,
                    ProcurementNumber = report.ProcurementNumber,
                    ReportPath = report.ReportPath,
                    GeneratedAt = report.GeneratedAt
                })
                .ToListAsync(cancellationToken);

            return Results.Ok(reports);
        })
    .WithName("GetReports")
    .WithSummary("Список отчётов")
    .WithOpenApi();

// Ручной запуск ежедневного дайджеста (ТЗ §10): команда публикуется в шину,
// формирование выполняет Reporting.Worker, поэтому ответ — 202 Accepted.
app.MapPost("/api/digest/trigger",
        async (IPublishEndpoint publishEndpoint, CancellationToken cancellationToken) =>
        {
            string correlationId = Guid.NewGuid().ToString();
            DateTime requestedAt = DateTime.UtcNow;

            await publishEndpoint.Publish(new DigestTriggerRequested
            {
                RequestedAt = requestedAt,
                CorrelationId = correlationId,
                RequestedBy = "api"
            }, cancellationToken);

            return Results.Accepted(value: new DigestTriggerResponse
            {
                CorrelationId = correlationId,
                RequestedAt = requestedAt
            });
        })
    .WithName("TriggerDigest")
    .WithSummary("Ручной запуск ежедневного дайджеста")
    .WithOpenApi();

app.Run();

/// <summary>
/// Точка входа Procurement.Api. Объявлена partial для интеграционных тестов
/// (<c>WebApplicationFactory&lt;Program&gt;</c>).
/// </summary>
public partial class Program;

