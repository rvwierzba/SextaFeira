using SextaFeira.Application.Agent;
using SextaFeira.Infrastructure.Storage;
using SextaFeira.WebApi.Realtime;

namespace SextaFeira.WebApi.Hosting;

/// <summary>
/// Pesquisas pedidas "para depois". A internet é consultada na hora, sem atrapalhar a conversa; o modelo só lê o resultado
/// quando ninguém está falando, e larga tudo se alguém começar. Depois, ela avisa em voz alta.
/// </summary>
public sealed class BackgroundTaskWorker(BackgroundTaskStore tasks, ConversationAgent agent, AssistantSessionService session, ILogger<BackgroundTaskWorker> logger) : BackgroundService
{
    private const int MaxAttempts = 3;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var (current, attempts, found, answer) = ("", 0, (string?)null, (ConversationAgent.BackgroundAnswer?)null);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            if (tasks.List().FirstOrDefault() is not { } task) continue;
            if (task.Id != current) (current, attempts, found, answer) = (task.Id, 0, null, null);
            try
            {
                if (answer == null && found == null && (found = await agent.SearchAsync(task.Query, stoppingToken)) == null)
                {
                    if (++attempts < MaxAttempts) { await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken); continue; }
                    answer = new($"Tentei pesquisar {task.Query}, mas não consegui agora.", []);
                }
                if (answer == null && !await session.WhenIdleAsync(async ct => answer = await agent.AnswerAsync(task.Query, found!, ct), stoppingToken)) continue;
                if (!await session.AnnounceAsync($"Sobre aquela pesquisa, {task.Query}: {answer!.Text}", task.DeviceId, answer.Trail)) continue;
                tasks.Remove(task.Id);
                _ = session.PrefetchAsync(CancellationToken.None);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Falha na pesquisa em segundo plano");
                if (++attempts >= MaxAttempts) answer = new($"Tentei pesquisar {task.Query}, mas não consegui agora.", []);
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
    }
}
