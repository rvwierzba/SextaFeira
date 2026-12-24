using System.Diagnostics;
using SextaFeira.Domain.Agent;

namespace SextaFeira.Infrastructure.Voice;

/// <summary>
/// O ouvido do celular. O leve está sempre pronto. Por cima dele entra o reconhecimento do próprio Android, se passar na
/// prova, ou o mesmo ouvido da web, se couber. Quem decide é a medição, não o nome do celular.
/// </summary>
public sealed class PhoneEar : ISpeechToText, IDisposable
{
    // Legenda enquanto a pessoa fala: só se ouvir 4 s de som levar menos que isto. Acima, atrasaria a transcrição final.
    private const double FastEnough = 0.45;
    /// <summary>Esperar mais que isto para entender 4 s de fala mata a conversa: aí vale mais o leve.</summary>
    public const double TooSlow = 3;

    private sealed record Ear(Func<float[], CancellationToken, string> Listen, IDisposable Model);

    private readonly SemaphoreSlim _lock = new(1, 1);
    private Ear? _ear;
    private ISystemEar? _system;

    private int _systemFailures;

    public bool IsReady => _ear != null;
    public bool IsFast { get; private set; }
    /// <summary>A pasta do ouvido grande em uso; nula com o leve.</summary>
    public string? Best { get; private set; }
    public string Status { get; private set; } = "carregando";
    /// <summary>Quanto leva para ouvir 4 segundos de som neste aparelho.</summary>
    public double SecondsForFour { get; private set; }

    /// <summary>Está usando o reconhecimento do Android.</summary>
    public bool IsSystem => _system != null;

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
            var ear = _ear ?? throw new InvalidOperationException("O ouvido ainda não carregou.");
            var watch = Stopwatch.StartNew();
            if (_system is { } system)
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(TimeSpan.FromSeconds(2 + samples.Length / 16000.0));
                // Vazio também cai no leve: o do Android às vezes se cala em falas curtas, como "para".
                try { if (await system.ListenAsync(pcm16Mono16k, limit.Token) is { Length: > 0 } heard) return new TranscriptionResult(heard, 0, watch.Elapsed); }
                catch (Exception) when (!ct.IsCancellationRequested) { if (++_systemFailures >= 3) _system = null; }
            }
            var text = await Task.Run(() => ear.Listen(samples, ct), ct);
            return new TranscriptionResult(text, 0, watch.Elapsed);
        }
        finally { _lock.Release(); }
    }

    public void Dispose() => _ear?.Model.Dispose();
}
