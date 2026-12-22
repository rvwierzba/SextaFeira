using SextaFeira.Application.Agent;
using SextaFeira.Infrastructure.Tools;
using SextaFeira.WebApi.Realtime;

namespace SextaFeira.WebApi.Hosting;

/// <summary>Conta em voz alta quando uma mudança termina, assim que ninguém estiver falando, e já deixa a pergunta seguinte aberta.</summary>
public sealed class ProgrammerAnnouncer(ProgrammerBridge bridge, AssistantSessionService session, ConversationAgent agent, ILogger<ProgrammerAnnouncer> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            if (!bridge.ToTell.TryPeek(out var news)) continue;
            try
            {
                var told = await session.AnnounceAsync(news.Text, news.DeviceId, added: conversation =>
                {
                    if (news.Offer is not { Ok: true } result) return;
                    if (result.Files.Count > 0) agent.Offer(conversation, ProgrammerTools.Decide);
                    else if (result.Summary.TrimEnd().EndsWith('?')) agent.Offer(conversation, ProgrammerTools.Answer, new { programmer = result.Programmer });
                });
                if (told) bridge.ToTell.TryDequeue(out _);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested) { logger.LogWarning(ex, "Falha ao contar a mudança"); bridge.ToTell.TryDequeue(out _); }
        }
    }
}
