# syntax=docker/dockerfile:1

# ===== Стадия сборки (SDK .NET 8) =====
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

# Кэшируемый слой restore: копируются только файлы проектов.
COPY ["src/Procurement.Shared/Procurement.Shared.csproj", "src/Procurement.Shared/"]
COPY ["src/Procurement.Data/Procurement.Data.csproj", "src/Procurement.Data/"]
COPY ["src/Procurement.Api/Procurement.Api.csproj", "src/Procurement.Api/"]
RUN dotnet restore "src/Procurement.Api/Procurement.Api.csproj"

# Исходники и публикация.
COPY src/ src/
RUN dotnet publish "src/Procurement.Api/Procurement.Api.csproj" \
    -c Release \
    -o /app/publish \
    /p:UseAppHost=false \
    --no-restore

# ===== Runtime-стадия (ASP.NET Core 8) =====
FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS final
WORKDIR /app

# В .NET 8 образом по умолчанию используется порт 8080 (ASPNETCORE_HTTP_PORTS).
EXPOSE 8080

COPY --from=build /app/publish .

ENTRYPOINT ["dotnet", "Procurement.Api.dll"]
