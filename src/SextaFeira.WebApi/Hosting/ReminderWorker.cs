using SextaFeira.Application.Agent;
using SextaFeira.Infrastructure.Storage;
using SextaFeira.WebApi.Realtime;
using SextaFeira.Infrastructure.Realtime;

namespace SextaFeira.WebApi.Hosting;

/// <summary>Avisa em voz alta quando um timer ou lembrete vence. Se não há dispositivo conectado, espera um conectar.</summary>
public sealed class ReminderWorker(ReminderStore reminders, AssistantSessionService session, ILogger<ReminderWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                var now = DateTimeOffset.UtcNow;
                if (reminders.Due(now).FirstOrDefault() is { } r && await session.AnnounceAsync(Phrase(r, now), r.DeviceId))
                    reminders.Remove(r.Id);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Falha ao avisar lembrete"); }
        }
    }

    private static string Phrase(Reminder r, DateTimeOffset now)
    {
        var late = now - r.DueAt > TimeSpan.FromMinutes(2)
            ? $" Era para {TimeZoneInfo.ConvertTime(r.DueAt, SystemPromptBuilder.BrasiliaTimeZone):dd/MM 'às' HH:mm}." : "";
        if (r.IsTimer) return (r.Text.Length > 0 ? $"Acabou o tempo: {r.Text}." : "Seu timer acabou.") + late;
        return $"Lembrete: {r.Text}.{late}";
    }
}
