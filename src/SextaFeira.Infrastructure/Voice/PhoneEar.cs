using System.Diagnostics;
using SextaFeira.Domain.Agent;

namespace SextaFeira.Infrastructure.Voice;

/// <summary>
/// O ouvido do celular. O leve está sempre pronto. Por cima dele entra o reconhecimento que vem no Android, ao vivo, se
/// passar na prova, ou o mesmo ouvido da web, se couber. Quem decide é a medição, não o nome do celular.
/// </summary>
public sealed class PhoneEar : ISpeechToText, IDisposable
{
    // Legenda enquanto a pessoa fala: só se ouvir 4 s de som levar menos que isto. Acima, atrasaria a transcrição final.
    private const double FastEnough = 0.3;
    /// <summary>Esperar mais que isto para entender 4 s de fala mata a conversa: aí vale mais o leve.</summary>
    public const double TooSlow = 1.2;

    private sealed record Ear(Func<float[], CancellationToken, string> Listen, IDisposable Model);

    private readonly SemaphoreSlim _lock = new(1, 1);
    private Ear? _ear;
    private ISystemEar? _system;

    private int _systemFailures;
    private static readonly TimeSpan Breath = TimeSpan.FromSeconds(3);
    private DateTime _systemRestsUntil;

    public bool IsReady => _ear != null || _system != null;
    public bool IsFast { get; private set; }
    /// <summary>A pasta do ouvido grande em uso; nula com o leve.</summary>
    public string? Best { get; private set; }
    public string Status { get; private set; } = "carregando";
    /// <summary>Quanto leva para ouvir 4 segundos de som neste aparelho.</summary>
    public double SecondsForFour { get; private set; }

    /// <summary>Está usando o reconhecimento do Android.</summary>
    public bool IsSystem => _system != null;
    public string? SystemName => _system?.Name;
    /// <summary>Falhou: descansa 3 s, e um minuto depois de três seguidas (sem internet, por exemplo). Enquanto isso, fica o ouvido daqui.</summary>
    private ISystemEar? Awake => DateTime.UtcNow < _systemRestsUntil ? null : _system;

    /// <summary>Passa a usar o reconhecimento do Android, que já passou na prova. O leve continua pronto para quando ele falhar.</summary>
    public void UseSystem(ISystemEar? ear) => (_system, IsFast) = (ear, ear == null && SecondsForFour < FastEnough); // a legenda provisória fica de fora: ele ouve uma coisa por vez

    /// <summary>Carrega o ouvido leve, já baixado.</summary>
    public void LoadLight()
    {
        var light = TransducerEar.Load(LightEar.Folder);
        Use(new((s, _) => TransducerEar.Decode(light, s), light), best: null, limit: double.MaxValue);
    }

    /// <summary>Carrega o ouvido da web, já baixado. Falso se é lento demais aqui; o que estava em uso continua.</summary>
    public bool LoadBest(string folder)
    {
        Parakeet.Prepare(folder);
        var best = new Parakeet(folder, lean: true);
        return Use(new(best.Listen, best), best: folder, limit: TooSlow);
    }

    private bool Use(Ear ear, string? best, double limit)
    {
        var watch = Stopwatch.StartNew();
        ear.Listen(new float[4 * 16000], default);
        var seconds = watch.Elapsed.TotalSeconds;
        if (seconds > limit) { ear.Model.Dispose(); return false; }
        _lock.Wait(); // não troca no meio de uma frase
        try
        {
            _ear?.Model.Dispose();
            (_ear, Best, SecondsForFour, IsFast, Status) = (ear, best, seconds, seconds < FastEnough, "pronto");
        }
        finally { _lock.Release(); }
        return true;
    }

    public async Task<TranscriptionResult> TranscribeAsync(ReadOnlyMemory<byte> pcm16Mono16k, CancellationToken ct = default)
    {
        var samples = Pcm.ToFloat(pcm16Mono16k.Span);
        await _lock.WaitAsync(ct);
        try
        {
            var watch = Stopwatch.StartNew();
            if (Awake is { } system)
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(TimeSpan.FromSeconds(2 + samples.Length / 16000.0));
                // Vazio também cai no leve: o do Android às vezes se cala em falas curtas, como "para".
                try { if (await system.ListenAsync(pcm16Mono16k, limit.Token) is { Length: > 0 } heard) { _systemFailures = 0; return new TranscriptionResult(heard, 0, watch.Elapsed); } }
                catch (Exception) when (!ct.IsCancellationRequested) { Failed(); }
            }
            var ear = _ear ?? throw new InvalidOperationException("O ouvido ainda não carregou.");
            var text = await Task.Run(() => ear.Listen(samples, ct), ct);
            return new TranscriptionResult(text, 0, watch.Elapsed);
        }
        finally { _lock.Release(); }
    }

    // ── Ao vivo ───────────────────────────────────────────────

    // A frase inteira chega logo depois da última palavra. Passou disto, o ouvido daqui responde antes.
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(1.8);
    /// <summary>Fala curta como "para": o Android às vezes se cala, e o ouvido daqui entende.</summary>
    private const double ShortSeconds = 1.8;

    /// <summary>Começa a ouvir enquanto a pessoa fala. Nulo se o reconhecimento do Android não está em uso.</summary>
    public ISystemListening? OpenLive(Action<string> partial)
    {
        try { return Awake?.Open(partial); }
        catch (Exception) { Failed(); return null; }
    }

    /// <summary>O que foi entendido ao vivo. Se não deu certo, lança, e quem chamou ouve de novo pelo caminho comum.</summary>
    public async Task<TranscriptionResult> FinishLiveAsync(ISystemListening live, double seconds)
    {
        var watch = Stopwatch.StartNew();
        using var limit = new CancellationTokenSource(Patience);
        string heard;
        try { heard = await live.FinishAsync(limit.Token); _systemFailures = 0; }
        catch (Exception) { live.Cancel(); Failed(); throw; }
        if (heard.Length == 0 && seconds < ShortSeconds && _ear != null) throw new InvalidOperationException("Fala curta sem resposta.");
        return new TranscriptionResult(heard, 0, watch.Elapsed);
    }

    private void Failed()
    {
        // Descansa já na primeira: a fala que falhou é ouvida de novo, e insistir no mesmo ouvido só gastaria tempo.
        var tired = ++_systemFailures >= 3;
        _systemRestsUntil = DateTime.UtcNow.Add(tired ? TimeSpan.FromMinutes(1) : Breath);
        if (tired) _systemFailures = 0;
    }

    public void Dispose() => _ear?.Model.Dispose();
}
