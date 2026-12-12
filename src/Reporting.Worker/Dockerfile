# syntax=docker/dockerfile:1

# ===== Стадия сборки (SDK .NET 8) =====
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

# Кэшируемый слой restore: копируются только файлы проектов.
COPY ["src/Procurement.Shared/Procurement.Shared.csproj", "src/Procurement.Shared/"]
COPY ["src/Procurement.Data/Procurement.Data.csproj", "src/Procurement.Data/"]
COPY ["src/Reporting.Worker/Reporting.Worker.csproj", "src/Reporting.Worker/"]
RUN dotnet restore "src/Reporting.Worker/Reporting.Worker.csproj"

# Исходники и публикация.
COPY src/ src/
RUN dotnet publish "src/Reporting.Worker/Reporting.Worker.csproj" \
    -c Release \
    -o /app/publish \
    /p:UseAppHost=false \
    --no-restore

# ===== Runtime-стадия (без SDK) =====
FROM mcr.microsoft.com/dotnet/runtime:8.0 AS final
WORKDIR /app

# QuestPDF (SkiaSharp) требует libfontconfig; DejaVu нужен для кириллицы в генерируемых PDF.
RUN apt-get update \
    && apt-get install -y --no-install-recommends libfontconfig1 fonts-dejavu-core \
    && rm -rf /var/lib/apt/lists/*

COPY --from=build /app/publish .

ENTRYPOINT ["dotnet", "Reporting.Worker.dll"]
