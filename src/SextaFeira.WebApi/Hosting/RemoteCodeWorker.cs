using SextaFeira.Infrastructure.Tools;

namespace SextaFeira.WebApi.Hosting;

/// <summary>Olha de minuto em minuto se o celular pediu uma mudança no código. Sem o GitHub ou sem o ajudante, não faz nada.</summary>
public sealed class RemoteCodeWorker(RemoteCodeDesk desk, ILogger<RemoteCodeWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        string? told = null; // o mesmo problema não enche o registro
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { await desk.StepAsync(stoppingToken); told = null; }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested) { if (told != ex.Message) logger.LogWarning("Pedidos do celular: {Erro}", told = ex.Message); }
        }
    }
}
