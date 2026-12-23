using SextaFeira.Application.Agent;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Mcp;
using SextaFeira.Infrastructure.Tools;
using SextaFeira.WebApi.Realtime;
using SextaFeira.Infrastructure.Realtime;

namespace SextaFeira.WebApi.Hosting;

/// <summary>Conta em voz alta quando uma mudança termina, assim que ninguém estiver falando, e já deixa a pergunta seguinte aberta.</summary>
public sealed class ProgrammerAnnouncer(ProgrammerBridge bridge, McpManager mcp, ComputerTools computer, AssistantSessionService session, ConversationAgent agent, ILogger<ProgrammerAnnouncer> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            if (bridge.ToDrive.TryDequeue(out var made)) bridge.ToTell.Enqueue(new(await SaveAsync(made.Result, stoppingToken), made.DeviceId, null));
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

    private static readonly Dictionary<string, string> Types = new()
    {
        ["docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document", ["xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        ["pdf"] = "application/pdf", ["md"] = "text/markdown", ["txt"] = "text/plain", ["html"] = "text/html", ["csv"] = "text/csv", ["png"] = "image/png", ["jpg"] = "image/jpeg", ["webp"] = "image/webp",
    };

    /// <summary>Guarda no Drive. Word e Excel viram Google Docs e Planilhas, que a pessoa pode editar.</summary>
    private async Task<string> SaveAsync(MadeResult made, CancellationToken ct)
    {
        try
        {
            var google = made.Format is "docx" or "xlsx";
            var (ok, text) = await mcp.CallAsync("drive", "create_file", new Dictionary<string, object?>
            {
                ["title"] = google ? made.Title : $"{made.Title}.{made.Format}", ["contentMimeType"] = Types[made.Format], ["base64Content"] = Convert.ToBase64String(made.Content!), ["disableConversionToGoogleType"] = !google,
            }, ct);
            if (ok)
            {
                if (System.Text.RegularExpressions.Regex.Match(text, @"https://(?:docs|drive)\.google\.com/[^\s""\\]+") is { Success: true } link) computer.LastLink = link.Value;
                return $"Pronto. {made.Text} Guardei no seu Google Drive, com o nome {made.Title}. Para ver, diz: abre o documento.".Replace("  ", " ");
            }
            logger.LogWarning("O Drive recusou o arquivo: {Erro}", text.Length > 300 ? text[..300] : text);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested) { logger.LogWarning(ex, "Falha ao guardar no Drive"); }
        return $"Escrevi o documento {made.Title}, mas o Google Drive não aceitou o arquivo. Pede de novo para salvar no computador.";
    }
}
