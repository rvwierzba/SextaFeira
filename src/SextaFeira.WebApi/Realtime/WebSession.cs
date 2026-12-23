using Microsoft.AspNetCore.SignalR;
using SextaFeira.Application.Agent;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Mcp;
using SextaFeira.Infrastructure.Realtime;
using SextaFeira.Infrastructure.Storage;
using SextaFeira.Infrastructure.Voice;

namespace SextaFeira.WebApi.Realtime;

/// <summary>Os eventos da conversa pelo SignalR.</summary>
public sealed class SignalRScreens(IHubContext<AssistantHub> hub) : IScreens
{
    public Task AllAsync(string name, object? data, CancellationToken ct) => Send(hub.Clients.All, name, data, ct);
    public Task OneAsync(string connectionId, string name, object? data, CancellationToken ct) => Send(hub.Clients.Client(connectionId), name, data, ct);
    private static Task Send(IClientProxy to, string name, object? data, CancellationToken ct) => data == null ? to.SendAsync(name, ct) : to.SendAsync(name, data, ct);
}

/// <summary>A conversa comum com o que só o servidor tem: ajudante do computador, serviços e transcrição na nuvem.</summary>
internal static class WebSession
{
    public static AssistantSessionService Create(IServiceProvider sp)
    {
        var (screens, settings, computer) = (sp.GetRequiredService<IScreens>(), sp.GetRequiredService<ISettingsStore>(), sp.GetRequiredService<IComputerBridge>());
        var cloud = sp.GetRequiredService<CloudTranscriber>();
        settings.Changed += _ => screens.AllAsync("settingsChanged");
        sp.GetRequiredService<ConnectionService>().SetupRequested += id => screens.AllAsync("connectService", id);
        return new(screens, sp.GetRequiredService<ConversationAgent>, sp.GetRequiredService<ISpeechToText>(), sp.GetRequiredService<ITextToSpeech>(), settings,
            sp.GetRequiredService<FileConversationStore>(), sp.GetRequiredService<ILogger<AssistantSessionService>>(), pcm => cloud.TranscribeAsync(pcm),
            // No computador com o ajudante, ele abre o navegador: sem clique, um site não pode abrir janela.
            async (device, page) => device.Kind == "desktop" && computer.RefuseComputer(device.CompanionKey) == null
                && (await computer.ComputerAsync(device.CompanionKey, new(ComputerActions.Open, page.Url), CancellationToken.None)).Ok);
    }
}
