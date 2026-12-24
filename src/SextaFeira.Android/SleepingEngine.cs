using System.Runtime.CompilerServices;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Engines;

namespace SextaFeira.Android;

/// <summary>
/// O modelo do próprio celular, que ocupa mais de 1 GB. Com o Gemma respondendo pela internet ele fica fora da memória, e só
/// acorda quando a internet cai ou a cota acaba.
/// </summary>
public sealed class SleepingEngine(string model, Func<bool> downloaded, LlamaServerProcess server, Func<IChatEngine> connect, IHttpClientFactory http) : IChatEngine, IDisposable
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    private IChatEngine? _awake;
    private long _usedAt = Environment.TickCount64;
    private int _using;

    public string Id => "llama";
    public string DisplayName => "modelo do celular";
    public bool IsLocal => true;
    public string CurrentModel => model;
    public bool IsConfigured => downloaded();
    /// <summary>Está na memória agora.</summary>
    public bool IsAwake => _awake != null && server.ProcessId != null;
    public TimeSpan Unused => TimeSpan.FromMilliseconds(Environment.TickCount64 - Volatile.Read(ref _usedAt));

    public async Task WakeAsync(CancellationToken ct)
    {
        if (IsAwake) return;
        if (!downloaded()) throw new InvalidOperationException("O modelo do celular não foi baixado.");
        await _lock.WaitAsync(ct);
        try
        {
            if (IsAwake) return;
            _awake = null;
            try { await server.StartAsync(http, ct); }
            catch { server.Stop(); throw; } // interrompido no meio, ficaria ocupando a memória sem dono
            _awake = connect();
            Volatile.Write(ref _usedAt, Environment.TickCount64);
        }
        finally { _lock.Release(); }
    }

    /// <summary>Sai da memória. Falso se está respondendo agora.</summary>
    public bool Sleep()
    {
        if (Volatile.Read(ref _using) > 0 || !_lock.Wait(0)) return false;
        try { _awake = null; server.Stop(); return true; }
        finally { _lock.Release(); }
    }

    public Task<bool> IsLoadedAsync(CancellationToken ct = default) => Task.FromResult(IsAwake);

    public Task<EngineHealth> CheckHealthAsync(CancellationToken ct = default) => Task.FromResult(new EngineHealth(downloaded(), IsAwake ? "Pronto." : downloaded() ? "De reserva." : "Falta baixar.", downloaded() ? [model] : []));

    public async Task<bool> AnchorAsync(ChatRequest request, CancellationToken ct = default)
    {
        await WakeAsync(ct);
        return _awake is { } engine && await engine.AnchorAsync(request, ct);
    }

    public async IAsyncEnumerable<ChatEvent> StreamChatAsync(ChatRequest request, [EnumeratorCancellation] CancellationToken ct = default)
    {
        Interlocked.Increment(ref _using);
        try
        {
            var slept = !IsAwake;
            await WakeAsync(ct);
            if (slept && _awake is { } woken) await woken.AnchorAsync(request, ct); // as instruções já lidas voltam do disco, em vez de meio minuto lendo
            await foreach (var e in (_awake ?? throw new InvalidOperationException("O modelo do celular fechou.")).StreamChatAsync(request, ct)) yield return e;
        }
        finally { Interlocked.Decrement(ref _using); Volatile.Write(ref _usedAt, Environment.TickCount64); }
    }

    public void Dispose() => server.Dispose();
}
