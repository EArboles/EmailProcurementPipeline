# EmailProcurementPipeline

Отказоустойчивая система автоматической обработки входящей почты для отдела закупок: классификация писем, извлечение данных из PDF, ведение закупок в БД, маршрутизация, генерация итоговых отчётов и ежедневных дайджестов, REST API, просмотр DLQ и контейнеризация.

> **Статус:** v0.4.0. Реализованы все ключевые бизнес-процессы, REST API с фильтрацией, приём писем через API, ежедневный дайджест, полная маршрутизация писем, нагрузочные тесты и контейнеризация (163 теста, включая интеграционные на Testcontainers).

---

## Зачем этот проект

Идея родилась из реального проекта, который был технически выполнен, но не прижился в отделе закупок: отдел отказался подстраиваться под правила программы, а спорный инцидент (повторно объявленная закупка с тем же номером была отнесена к «Ошибкам») показал, что бизнес-правила важнее кода.

Этот пет-проект — переосмысление того опыта: те же требования, но с явной фиксацией бизнес-правил, конфигурируемостью и архитектурой, готовой к расширению. Подробнее — в [техническом задании](docs/technical-spec.md).

---

## Стек

- **Платформа:** C# / .NET 8
- **Фреймворки:** MassTransit (RabbitMQ), Quartz.NET, ASP.NET Core Web API, Worker Service
- **БД:** PostgreSQL (EF Core 8, единый `ProcurementDbContext`)
- **Файловое хранилище:** локальная ФС (эмуляция S3/SharePoint)
- **Библиотеки:** PdfPig (парсинг PDF), QuestPDF (генерация PDF), Serilog (логирование), Swashbuckle (Swagger)
- **Инфраструктура:** Docker, Docker Compose
- **Тестирование:** xUnit, Moq, EF Core InMemory, Testcontainers (PostgreSQL), FakeTimeProvider
- **CI/CD:** GitHub Actions (unit, integration, docker-build jobs)

---

## Архитектура

Событийно-ориентированная архитектура (EDA) на базе RabbitMQ.

```
[API: POST /api/emails] ──┐
                          ▼
Ingestion.Worker ──► [email.received] ──► Storage.Worker
                                              │
                                              ├──► PostgreSQL (единая БД)
                                              ├──► файловое хранилище
                                              └──► [AutoReplyRequired] ──► AutoReplyConsumer

Reporting.Worker (Quartz.NET) ──► проверяет БД на закупки с истёкшим сроком ──► генерирует report.pdf
                               ──► раз в день формирует дайджест ──► [DigestReady] ──► EmulatorMailSender

Procurement.Api (ASP.NET Core) ──► Swagger, health, письма, закупки, контрагенты, отчёты, дайджест, DLQ
```

Ключевые принципы:

- **Идемпотентность** — повторная обработка письма не создаёт дубликатов (проверка по `MessageId`, уникальные индексы в БД, SHA-256 для файлов).
- **Отказоустойчивость** — Retry (3 попытки, экспоненциальный backoff) и DLQ для ручного разбора.
- **Конфигурируемость** — regex номера закупки, шаблоны PDF, инструкции маршрутизации (КИМ), ключевые слова, источники номера (`NumberSources`), стратегия при ошибках парсинга (`FallbackOnNoMatch`), имена папок — всё в `appsettings.json`.
- **Маршрутизация** — обработанные письма перемещаются в папки «Обработано (Домашний домен/Контрагенты)», «Прочее», «Ошибки».
- **Единая модель данных** — все сущности (письма, закупки, вложения, отчёты) в проекте `Procurement.Data`.
- **Симуляция времени** — `TimeProvider` позволяет прогонять сценарии за несколько виртуальных дней (нагрузочные тесты).
- **Контейнеризация** — все сервисы запускаются одной командой `docker compose up -d`.

Полное описание — в [docs/technical-spec.md](docs/technical-spec.md).

---

## Как запустить

### Вариант 1: Docker Compose (рекомендуется)

```bash
# 1. Скопировать шаблон переменных окружения и задать пароли
cp .env.example .env

# 2. Поднять всю систему (PostgreSQL, RabbitMQ, все воркеры и API)
docker compose up -d --build

# Swagger: http://localhost:5000/swagger
# RabbitMQ Management: http://localhost:15672
```

> Миграции БД применяются автоматически при старте `Storage.Worker`.

### Вариант 2: Локальный запуск

```bash
# 1. Поднять инфраструктуру (PostgreSQL + RabbitMQ)
docker compose up -d postgres rabbitmq

# 2. Применить миграции БД
dotnet ef database update --project src/Procurement.Data --startup-project src/Storage.Worker

# 3. Запустить воркеры и API (в разных терминалах)
dotnet run --project src/Ingestion.Worker   # отправляет тестовые письма (эмулятор)
dotnet run --project src/Storage.Worker     # обрабатывает письма
dotnet run --project src/Reporting.Worker   # генерирует отчёты и дайджесты (Quartz)
dotnet run --project src/Procurement.Api    # REST API + Swagger
```

> **Swagger:** `http://localhost:5176/swagger` (в Development).
> **Проверка отчёта:** создайте закупку с истёкшим `Deadline` (или обновите в БД), и `Reporting.Worker` сгенерирует `report.pdf` в папке закупки.

---

## API

### Письма (`EmailsController`)
- `POST /api/emails` — приём JSON-письма (публикация в RabbitMQ).
- `GET /api/emails?status=Failed` — список писем с фильтром по статусу.

### Закупки (`ProcurementsController`)
- `GET /api/procurements` — список с фильтрами (`status`, `from`, `to`, `responsible`).
- `GET /api/procurements/{number}` — детали (включая контрагентов и количество вложений).
- `GET /api/procurements/{number}/attachments` — вложения закупки.
- `GET /api/procurements/{number}/report` — метаданные отчёта.

### Контрагенты (`ContractorsController`)
- `GET /api/contractors` — домены с количеством закупок.
- `GET /api/contractors/{domain}/procurements` — закупки контрагента.

### Отчёты (`ReportsController`)
- `GET /api/reports` — список с фильтрами (`procurementNumber`, `from`, `to`).

### Дайджест (`DigestController`)
- `POST /api/digest/trigger` — ручной запуск (тело: `{ "date": "yyyy-MM-dd" }`).

### DLQ (`DlqController`)
- `GET /api/dlq` — список сообщений с фильтрами (`queueName`, `from`, `to`).
- `POST /api/dlq/{messageId}/requeue` — вернуть сообщение в обработку.

### Служебные
- `GET /health` — health-check (проверка БД).

---

## Структура репозитория

```
/
├── docs/
│   └── technical-spec.md          # техническое задание
├── src/
│   ├── Procurement.Data/          # единый DbContext, сущности, миграции
│   ├── Procurement.Shared/        # контракты событий, интерфейсы (IMailSource, IMailRouter)
│   ├── Ingestion.Worker/          # эмулятор почты, публикация событий
│   ├── Storage.Worker/            # классификация, парсинг PDF, маршрутизация, БД
│   ├── Reporting.Worker/          # Quartz Jobs (отчёты, дайджест), генерация PDF
│   └── Procurement.Api/           # REST API (Swagger, health, письма, закупки, отчёты, DLQ)
├── tests/
│   ├── Procurement.Shared.Tests/  # контракты событий
│   ├── Procurement.Data.Tests/    # модель EF Core (unit + integration)
│   ├── Ingestion.Worker.Tests/    # EmulatorMailSource, Worker
│   ├── Storage.Worker.Tests/      # консьюмеры, PDF-парсер, файловое хранилище, маршрутизация
│   ├── Reporting.Worker.Tests/    # Jobs, дайджест (unit + integration)
│   ├── Procurement.Api.Tests/     # API endpoints (integration, в т.ч. PostgreSQL)
│   ├── LoadTests/                 # нагрузочные тесты (500 писем + 200 реалистичных)
│   └── Procurement.Testing/       # общие хелперы (PdfTestHelper, Testcontainers)
├── .github/workflows/dotnet.yml   # CI (unit, integration, docker-build jobs)
├── docker-compose.yml
├── .env.example
├── .editorconfig
├── AGENTS.md
├── README.md
└── LICENSE
```

---

## Roadmap

### v0.1.0 (✅ завершён)
- [x] Обработка почты, парсинг PDF, сохранение вложений, идемпотентность.
- [x] Retry/DLQ, защита от автоответов, инструкции маршрутизации (КИМ).
- [x] Отчётность через Quartz.NET.

### v0.2.0 (✅ завершён)
- [x] REST API (Swagger, health, эндпоинты закупок/отчётов, триггер дайджеста).
- [x] Ежедневный дайджест (Quartz.NET, PDF, рассылка-заглушка).
- [x] 121+ тест (unit + integration с Testcontainers).
- [x] CI/CD (GitHub Actions, unit + integration jobs).
- [x] Вынос `NumberSources` и `FallbackOnNoMatch` в конфигурацию.

### v0.3.0 (✅ завершён)
- [x] Маршрутизация обработанных писем (§3.3.4).
- [x] Классификация `Other` для писем без вложений (§7.3).
- [x] Вынос имён папок в конфигурацию (`MailSettings`).
- [x] Внедрение `TimeProvider` для симуляции времени.
- [x] Нагрузочный тест (500 писем, 227 писем/с).
- [x] Реалистичный нагрузочный тест (200 писем, 10 закупок, 126 писем/с).
- [x] 141 тест (unit + integration).

### v0.4.0 (✅ текущий релиз)
- [x] Контейнеризация всех сервисов (`docker compose up -d`).
- [x] Расширение API: фильтрация, вложенные ресурсы (без пагинации).
- [x] Swagger-атрибуты (теги, описания, коды ответов).
- [x] Эндпоинт просмотра DLQ + возврат сообщений в обработку (`requeue`).
- [x] Приём писем через API (`POST /api/emails`) и просмотр писем (`GET /api/emails`).
- [x] Расширение схемы событий (`OccurredAt`/`CorrelationId`).
- [x] PostgreSQL-тесты для API (Testcontainers).
- [x] CI: триггер на `release/**` + сборка Docker-образов.
- [x] 163 теста (unit + integration).

**Out of scope:** реальный коннектор Exchange/Outlook, S3/SharePoint, UI, реальный SMTP-коннектор (рассылка остаётся заглушкой).

---

## Бизнес-правила

Кратко (полностью — в [§7 ТЗ](docs/technical-spec.md#7-бизнес-правила-и-известные-ловушки)):

- **Один номер — одна закупка.** Переторжка не создаёт новую закупку, а меняет состояние существующей.
- **Вложения переторжки не смешиваются с первичными** — разные папки.
- **Письмо без вложений — не ошибка** — не уходит в DLQ, классифицируется как `Other`.
- **Один `MessageId` — одна обработка** — проверка до сохранения.
- **Отчёт генерируется только после истечения срока подачи заявок** (Quartz.NET).
- **Номер закупки берётся из источников в порядке `Procurement:NumberSources`** (Subject/Pdf).
- **Маршрутизация**: объявления → «Обработано (Домашний домен)», отклики → «Обработано (Контрагенты)», ошибки → «Ошибки (…)», прочее → «Прочее».

---

## Лицензия

См. [LICENSE](LICENSE).