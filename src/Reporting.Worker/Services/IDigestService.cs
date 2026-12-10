namespace Reporting.Worker.Services;

/// <summary>
/// Сервис формирования ежедневного дайджеста (ТЗ §3.3.2): собирает закупки, завершённые
/// в заданном окне, генерирует PDF и публикует событие <c>DigestReady</c> для рассылки.
/// Вызывается из двух мест — <c>DigestJob</c> (по расписанию Quartz) и
/// <c>DigestTriggerRequestedConsumer</c> (по команде из API), поэтому логика вынесена в сервис.
/// </summary>
public interface IDigestService
{
    /// <summary>
    /// Формирует дайджест за текущий день и публикует событие рассылки.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>
    /// Путь к сформированному PDF-дайджесту либо <c>null</c>, если за окно не найдено
    /// ни одной завершённой закупки (в этом случае PDF не создаётся и событие не публикуется).
    /// </returns>
    Task<string?> RunAsync(CancellationToken cancellationToken = default);
}
