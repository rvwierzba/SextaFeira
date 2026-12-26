using System.Text.RegularExpressions;
using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SextaFeira.Application.Agent;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Engines;
using SextaFeira.Infrastructure.Storage;

namespace SextaFeira.Infrastructure.Voice;

/// <summary>
/// A voz da Sexta-feira: Erinome, feminina, brasileira, gerada no próprio aparelho e igual em todos os aparelhos.
/// É a única em português, por decisão do usuário; nas outras línguas, que ela não sabe, fala a <see cref="WorldVoice"/>. Não crie voz reserva: a reserva era de onde vinha o sotaque de Portugal.
/// Se esta falhar, aparece só a legenda.
/// </summary>
/// <param name="world">Fala as outras línguas. Sem ela, em outra língua fica só a legenda.</param>
public sealed class ErinomeVoice(IHttpClientFactory http, ILogger<ErinomeVoice> logger, WorldVoice? world = null) : ITextToSpeech, IHostedService, IDisposable
{
    // Versão fixa e conferida por SHA-256: o arquivo não muda sem alguém decidir.
    private const string Source = "https://huggingface.co/marcosremar2/pocket-tts-erinome-pt/resolve/d7b86bad86a10b2d806adf4946ebd93debdb7543/onnx/";
    public static readonly IReadOnlyList<ModelFile> Files =
    [
        File("flow_lm.onnx", 357_822_337, "3419f70cf742a92253a80b5eda4a49016c23493a0383af1458b0e6f19486e71e"),
        File("mimi_decoder.onnx", 41_284_679, "ab0ce7ffc3076c45f8dae7b2723a7588a9f0744ad7331a8c5b787db07160bf5d"),
        File("voice.bin", 3_686_400, "482d3c97ee187ccb60a23f3555b9a2d5562083926a0afed608b81b475e087213"),
        File("tokenizer.json", 247_014, "b33e269f7f042a763080d71ba087d74d2f6759674b238a723c028e436b1a25ab"),
    ];
    private static ModelFile File(string name, long size, string sha256) => new("erinome", name, Source + name, size, sha256);
    public static string Folder => Path.Combine(DataPaths.Models, "pocket-tts-erinome-pt");

    // Primeiro pedaço curto, para começar logo. Com o PC ocupado (o modelo ainda escrevendo a resposta), a voz sai quase
    // no ritmo da fala, ou mais devagar: aí junta mais som antes de começar, senão ela engasga no meio da frase.
    private const int FirstFrames = 4, BusyFirstFrames = 11, NextFrames = 6;
    private const double Comfortable = 1.4; // vezes o tempo real

    /// <summary>Quantos quadros juntar antes de começar a tocar, pela velocidade medida nos primeiros.</summary>
    internal static int FramesBeforePlaying(double speed, int letters)
    {
        if (speed >= Comfortable) return FirstFrames;
        var all = letters + 6; // fala normal: perto de um quadro por letra
        return Math.Clamp((int)Math.Ceiling(all * (1 - 0.9 * speed)), BusyFirstFrames, Math.Max(BusyFirstFrames, all));
    }

    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly CancellationTokenSource _stopping = new();
    private readonly SpokenCache _spoken = new();
    private PocketTts? _tts;

    public string Status { get; private set; } = "carregando";
    public bool IsReady => _tts != null;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _ = Task.Run(PrepareAsync, CancellationToken.None);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) { _stopping.Cancel(); return Task.CompletedTask; }

    private async Task PrepareAsync()
    {
        for (var wait = TimeSpan.FromSeconds(10); ; wait *= 2)
        {
            try
            {
                if (!ModelDownloader.AllReady(Files, Folder)) logger.LogInformation("Baixando a voz.");
                await new ModelDownloader(http).EnsureAllAsync(Files, Folder, new Percent("voz", Files.Sum(f => f.Size), s => Status = s), _stopping.Token);
                Load();
                return;
            }
            catch (OperationCanceledException) when (_stopping.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                Status = $"erro: {ex.Message}";
                logger.LogError(ex, "A voz não carregou. Nova tentativa em {Wait}.", wait);
                if (wait > TimeSpan.FromMinutes(10)) wait = TimeSpan.FromMinutes(5);
                try { await Task.Delay(wait, _stopping.Token); } catch (OperationCanceledException) { return; }
            }
        }
    }

    /// <summary>Carrega a voz já baixada.</summary>
    public void Load()
    {
        if (_tts != null) return;
        var loading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _loading = loading.Task;
        try { LoadNow(); }
        finally { loading.SetResult(); }
    }

    // Quem fala logo ao abrir recebe a resposta com voz: os últimos segundos de carga cabem enquanto ela pensa.
    private static readonly TimeSpan WaitForLoad = TimeSpan.FromSeconds(6);
    private Task? _loading;

    private void LoadNow()
    {
        Status = "carregando voz...";
        var tts = new PocketTts(Folder, Math.Clamp(Environment.ProcessorCount / 2, 1, 4), lean: OperatingSystem.IsAndroid());
        foreach (var _ in tts.Generate("Oi, tudo bem?", _stopping.Token)) { } // a primeira geração é lenta
        _tts = tts;
        Status = "pronta";
        logger.LogInformation("Voz pronta: Erinome.");
    }

    private async Task SpeakWhenLoadedAsync(string text, string language, Channel<byte[]> output, CancellationToken ct)
    {
        try
        {
            if (_loading is { } loading) await loading.WaitAsync(WaitForLoad, ct);
            if (_tts != null) await foreach (var piece in Speak(text, ct, language).ReadAllAsync(ct)) output.Writer.TryWrite(piece);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException) { } // fica a legenda
        finally { output.Writer.TryComplete(); }
    }

    public ChannelReader<byte[]> Speak(string text, CancellationToken ct = default, string language = SpokenLanguage.Portuguese)
    {
        if (!SpokenLanguage.IsPortuguese(language) && world != null) return world.Speak(text, language, ct);
        var output = Channel.CreateUnbounded<byte[]>(new() { SingleReader = true, SingleWriter = true });
        // Ainda baixando: não segura a resposta, vai só a legenda.
        if (_tts == null && _loading is { IsCompleted: false })
        {
            _ = SpeakWhenLoadedAsync(text, language, output, ct);
            return output.Reader;
        }
        if (_tts is not { } tts || !Regex.IsMatch(text, @"[\p{L}\p{N}]")) { output.Writer.Complete(); return output.Reader; }
        if (_spoken.Get(text) is { } ready)
        {
            foreach (var piece in ready) output.Writer.TryWrite(piece);
            output.Writer.Complete();
            return output.Reader;
        }
        _ = Task.Run(async () =>
        {
            try
            {
                await _lock.WaitAsync(ct); // atende por ordem de chegada
                try
                {
                    var pcm = new List<byte>();
                    var pieces = new List<byte[]>();
                    var (frames, target) = (0, FirstFrames);
                    var started = System.Diagnostics.Stopwatch.GetTimestamp();
                    foreach (var frame in tts.Generate(SpokenNames.ForVoice(text), ct))
                    {
                        pcm.AddRange(Pcm.FromFloat(frame));
                        if (++frames < target) continue;
                        if (target == FirstFrames)
                        {
                            target = FramesBeforePlaying(FirstFrames * PocketTts.FrameSeconds / System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalSeconds, text.Length);
                            if (target > FirstFrames) continue;
                        }
                        Send();
                        pcm.Clear();
                        (frames, target) = (0, NextFrames);
                    }
                    if (pcm.Count > 0) Send();
                    ct.ThrowIfCancellationRequested();
                    _spoken.Keep(text, pieces);

                    void Send() { pieces.Add(Pcm.ToWav([.. pcm], PocketTts.SampleRate)); output.Writer.TryWrite(pieces[^1]); }
                }
                finally { _lock.Release(); }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { logger.LogError(ex, "Falha ao gerar a voz."); }
            finally { output.Writer.TryComplete(); }
        }, CancellationToken.None);
        return output.Reader;
    }

    public void Dispose() { _stopping.Cancel(); _tts?.Dispose(); }
}
