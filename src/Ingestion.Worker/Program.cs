using Ingestion.Worker;
using Serilog;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddSerilog(lc => lc
    .MinimumLevel.Information()
    .WriteTo.Console()
);

builder.Services.AddHostedService<Worker>();

var host = builder.Build();
host.Run();