# EmailProcurementPipeline

Отказоустойчивая система автоматической обработки входящей почты для отдела закупок: классификация писем, извлечение данных из PDF, ведение закупок в БД, маршрутизация, генерация итоговых отчётов и ежедневных дайджестов.

> **Статус:** v0.3.0. Реализованы все ключевые бизнес-процессы, REST API, ежедневный дайджест, полная маршрутизация писем и нагрузочные тесты (141 тест, включая интеграционные на Testcontainers).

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
- **Библиотеки:** PdfPig (парсинг PDF), QuestPDF (генерация PDF), Serilog (логирование)
- **Инфраструктура:** Docker, Docker Compose
- **Тестирование:** xUnit, Moq, EF Core InMemory, Testcontainers (PostgreSQL), FakeTimeProvider
- **CI/CD:** GitHub Actions (разделение на unit и integration jobs)

---

## Архитектура

Событийно-ориентированная архитектура (EDA) на базе RabbitMQ.

```
Ingestion.Worker ──► [email.received] ──► Storage.Worker
                                              │
                                              ├──► PostgreSQL (единая БД)
                                              ├──► файловое хранилище
                                              └──► [AutoReplyRequired] ──► AutoReplyConsumer

Reporting.Worker (Quartz.NET) ──► проверяет БД на закупки с истёкшим сроком ──► генерирует report.pdf
                               ──► раз в день формирует дайджест ──► [DigestReady] ──► EmulatorMailSender

Procurement.Api (ASP.NET Core) ──► Swagger, health, просмотр закупок, отчётов, триггер дайджеста
```

Ключевые принципы:

- **Идемпотентность** — повторная обработка письма не создаёт дубликатов (проверка по `MessageId`, уникальные индексы в БД, SHA-256 для файлов).
- **Отказоустойчивость** — Retry (3 попытки, экспоненциальный backoff) и DLQ для ручного разбора.
- **Конфигурируемость** — regex номера закупки, шаблоны PDF, инструкции маршрутизации (КИМ), ключевые слова, источники номера (`NumberSources`), стратегия при ошибках парсинга (`FallbackOnNoMatch`), имена папок — всё в `appsettings.json`.
- **Маршрутизация** — обработанные письма перемещаются в папки «Обработано (Домашний домен/Контрагенты)», «Прочее», «Ошибки».
- **Единая модель данных** — все сущности (письма, закупки, вложения, отчёты) в проекте `Procurement.Data`.
- **Симуляция времени** — `TimeProvider` позволяет прогонять сценарии за несколько виртуальных дней (нагрузочные тесты).

Полное описание — в [docs/technical-spec.md](docs/technical-spec.md).

---

## Как запустить

```bash
# 1. Создать .env по шаблону и задать свои пароли
cp .env.example .env

# 2. Поднять всю систему (PostgreSQL, RabbitMQ и все сервисы)
docker compose up -d
```

Compose поднимает:
- `postgres` — БД (`localhost:15432`);
- `rabbitmq` — брокер (`localhost:5672`, UI `http://localhost:15672`);
- `ingestion-worker`, `storage-worker`, `reporting-worker` — воркеры;
- `procurement-api` — REST API на `http://localhost:5000` (Swagger: `http://localhost:5000/swagger`).

> Внутри Docker-сети сервисы обращаются к БД и RabbitMQ по именам сервисов (`postgres`, `rabbitmq`);
> строки подключения и учётные данные переопределяются переменными окружения в `docker-compose.yml`.
> Миграции EF Core применяет `Storage.Worker` при старте (с 3 повторами), отдельный шаг не нужен.
> Файлы (вложения, отчёты) сохраняются в общем volume `procurement_files`, внутри контейнеров — `/data`.

Локальный запуск без Docker (для отладки):

```bash
# 1. Поднять только инфраструктуру
docker compose up -d postgres rabbitmq

# 2. Запустить сервисы в разных терминалах
dotnet run --project src/Ingestion.Worker   # отправляет тестовые письма (эмулятор)
dotnet run --project src/Storage.Worker     # обрабатывает письма
dotnet run --project src/Reporting.Worker   # генерирует отчёты и дайджесты (Quartz)
dotnet run --project src/Procurement.Api    # REST API + Swagger
```

> **Swagger при локальном запуске:** `http://localhost:5176/swagger` (в Development).
> **Проверка отчёта:** создайте закупку с истёкшим `Deadline` (или обновите в БД), и `Reporting.Worker` сгенерирует `report.pdf` в папке закупки.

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
│   └── Procurement.Api/           # REST API (Swagger, health, закупки, отчёты)
├── tests/
│   ├── Procurement.Shared.Tests/  # контракты событий
│   ├── Procurement.Data.Tests/    # модель EF Core (unit + integration)
│   ├── Ingestion.Worker.Tests/    # EmulatorMailSource, Worker
│   ├── Storage.Worker.Tests/      # консьюмеры, PDF-парсер, файловое хранилище, маршрутизация
│   ├── Reporting.Worker.Tests/    # Jobs, дайджест (unit + integration)
│   ├── Procurement.Api.Tests/     # API endpoints (integration)
│   ├── LoadTests/                 # нагрузочные тесты (500 писем + 200 реалистичных)
│   └── Procurement.Testing/       # общие хелперы (PdfTestHelper, Testcontainers)
├── .github/workflows/dotnet.yml   # CI (unit + integration jobs)
├── docker-compose.yml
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

### v0.3.0 (✅ текущий релиз)
- [x] Маршрутизация обработанных писем (§3.3.4).
- [x] Классификация `Other` для писем без вложений (§7.3).
- [x] Вынос имён папок в конфигурацию (`MailSettings`).
- [x] Внедрение `TimeProvider` для симуляции времени.
- [x] Нагрузочный тест (500 писем, 227 писем/с).
- [x] Реалистичный нагрузочный тест (200 писем, 10 закупок, 126 писем/с).
- [x] 141 тест (unit + integration).

### v0.4.0 (планируется)
- [ ] Расширение схемы событий (§5.2).
- [ ] Контейнеризация всех сервисов.
- [ ] Эндпоинт просмотра DLQ в API (§10).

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