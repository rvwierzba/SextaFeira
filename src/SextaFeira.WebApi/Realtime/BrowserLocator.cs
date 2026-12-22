using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;
using SextaFeira.Domain.Agent;

namespace SextaFeira.WebApi.Realtime;

/// <summary>Pergunta a posição ao navegador de quem pediu. Fica na memória por cinco minutos, nunca em disco nem no registro.</summary>
public sealed class BrowserLocator(IHubContext<AssistantHub> screens) : ILocator
{
    internal static readonly TimeSpan Fresh = TimeSpan.FromMinutes(5), Patience = TimeSpan.FromSeconds(7);
    private readonly ConcurrentDictionary<string, DevicePosition> _known = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<DevicePosition?>> _waiting = new();

    public async Task<DevicePosition?> WhereAsync(string? deviceId, bool ask, CancellationToken ct)
    {
        if (deviceId == null) return null;
        if (_known.TryGetValue(deviceId, out var known) && DateTime.UtcNow - known.AtUtc < Fresh) return known;
        var answer = _waiting.GetOrAdd(deviceId, _ => new(TaskCreationOptions.RunContinuationsAsynchronously));
        await screens.Clients.All.SendAsync("locate", new { deviceId, ask }, ct);
        try { return await answer.Task.WaitAsync(Patience, ct); }
        catch (TimeoutException) { return null; }
        finally { _waiting.TryRemove(deviceId, out _); }
    }

    /// <summary>A resposta do aparelho. Sem números, ele não pode ou não quer dizer.</summary>
    public void Answer(string? deviceId, double? latitude, double? longitude, double? accuracy)
    {
        if (deviceId == null) return;
        DevicePosition? at = latitude is >= -90 and <= 90 && longitude is >= -180 and <= 180 && accuracy is >= 0 and < 1e7 ? new(latitude.Value, longitude.Value, accuracy.Value, DateTime.UtcNow) : null;
        if (at != null) _known[deviceId] = at; else _known.TryRemove(deviceId, out _);
        if (_waiting.TryGetValue(deviceId, out var waiting)) waiting.TrySetResult(at);
    }
}
