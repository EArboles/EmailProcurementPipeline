# syntax=docker/dockerfile:1

# ===== Стадия сборки (SDK .NET 8) =====
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

# Сначала копируются только файлы проектов: слой restore кэшируется,
# пока не меняются зависимости (PackageReference / ProjectReference).
COPY ["src/Procurement.Shared/Procurement.Shared.csproj", "src/Procurement.Shared/"]
COPY ["src/Procurement.Data/Procurement.Data.csproj", "src/Procurement.Data/"]
COPY ["src/Storage.Worker/Storage.Worker.csproj", "src/Storage.Worker/"]
RUN dotnet restore "src/Storage.Worker/Storage.Worker.csproj"

# Затем исходники и публикация без повторного restore.
COPY src/ src/
RUN dotnet publish "src/Storage.Worker/Storage.Worker.csproj" \
    -c Release \
    -o /app/publish \
    /p:UseAppHost=false \
    --no-restore

# ===== Runtime-стадия (без SDK) =====
FROM mcr.microsoft.com/dotnet/runtime:8.0 AS final
WORKDIR /app
COPY --from=build /app/publish .

ENTRYPOINT ["dotnet", "Storage.Worker.dll"]
