# AGENTS.md - Правила для ИИ-агента

## О проекте
Этот репозиторий — пет-проект **EmailProcurementPipeline**. 
Это событийно-ориентированная система (EDA) на базе .NET 8, RabbitMQ и PostgreSQL для автоматизации обработки почты отдела закупок. 
Полное ТЗ находится в `docs/technical-spec.md`. **ОБЯЗАТЕЛЬНО** прочитай его перед выполнением задач.

## Стек
- C# / .NET 8
- MassTransit 8.3.6 + RabbitMQ
- Entity Framework Core 8 + PostgreSQL (Npgsql)
- PdfPig (парсинг PDF)
- Serilog (логирование)

## Архитектура и структура
- `src/Procurement.Shared` — общие контракты (события), интерфейсы, настройки.
- `src/Ingestion.Worker` — читает почту, публикует событие `EmailReceived`.
- `src/Storage.Worker` — слушает `EmailReceived`, сохраняет данные в БД и файлы.
- `src/Reporting.Worker` — формирует отчеты.
- `src/Procurement.Api` — HTTP API (Swagger).

## Правила написания кода
1. **Стиль**: Используй современный C# (Primary Constructors). 
2. **Документация**: Для всех публичных классов, интерфейсов и методов **обязательно** пиши XML-комментарии (`/// <summary>`).
3. **Логирование**: Используй структурированное логирование Serilog (`_logger.LogInformation("Текст {Param}", param)`), не используй интерполяцию строк в логах.
4. **Идемпотентность**: Любая обработка сообщений должна проверять `MessageId` перед сохранением в БД.
5. **База данных**: Используй EF Core. Миграции создавай через `dotnet ef migrations add <Name> --project src/Storage.Worker`.
6. **Бизнес-правила**: Соблюдай правила из раздела 7 ТЗ (например, переторжка не создает новую закупку, а меняет статус существующей).

## Команды для проверки
После любых изменений в коде запускай:
- Сборка: `dotnet build`
- Инфраструктура (Docker): `docker compose up -d`
- Запуск конкретного сервиса: `dotnet run --project src/<ProjectName>`

## Запрещено
- Менять файлы в `docs/` без явного указания пользователя.
- Хардкодить пароли (используй `appsettings.Development.json`).
- Коммитить файлы `.env` или `appsettings.Development.json`.