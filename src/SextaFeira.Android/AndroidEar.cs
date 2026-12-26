using System.Threading.Channels;
using Android.Content;
using Android.OS;
using Android.Speech;
using SextaFeira.Infrastructure.Voice;

namespace SextaFeira.Android;

/// <summary>
/// Os reconhecimentos de fala que vêm no Android: o do Google, pela internet, o mesmo do ditado do teclado, e o que roda dentro do
/// aparelho. Recebem o som que a tela grava, aos pedaços, então não disputam o microfone e vão escrevendo enquanto a pessoa fala.
/// </summary>
public sealed class AndroidEar : ISystemEar
{
    private const string Language = "pt-BR";
    private const string Google = "com.google.android.";
    // O que ela mais ouve e o reconhecedor tende a trocar por palavra parecida.
    private static readonly string[] Expected = ["Sexta-feira", "Gmail", "e-mail", "Spotify", "GitHub", "YouTube", "WhatsApp", "LinkedIn", "Google Agenda", "lembrete", "lista de compras", "painel"];

    private readonly Context _context;
    private readonly ComponentName? _service; // nulo: o que roda dentro do aparelho
    private readonly Handler _main = new(Looper.MainLooper!); // o Android só aceita estas chamadas na thread da tela
    private SpeechRecognizer? _recognizer;

    private AndroidEar(Context context, ComponentName? service, string name) => (_context, _service, Name) = (context, service, name);

    public string Name { get; }
    public bool Online => _service != null;

    /// <summary>Do que mais acerta para o que menos. Quem escolhe entre eles é a prova.</summary>
    public static IReadOnlyList<ISystemEar> All(Context context)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(33)) return []; // antes disso, só ouviam direto do microfone
        var services = context.PackageManager!.QueryIntentServices(new Intent("android.speech.RecognitionService"), global::Android.Content.PM.PackageManager.ResolveInfoFlags.Of(0))
            .Select(r => r.ServiceInfo!).Where(s => s.PackageName!.StartsWith(Google, StringComparison.Ordinal) && !s.PackageName.Contains("aicore") && s.PackageName != "com.google.android.as");
        return services.Select(s => new AndroidEar(context, new ComponentName(s.PackageName!, s.Name!), $"do Google ({s.PackageName!.Split('.')[^1]})"))
            .Append(new AndroidEar(context, null, "do Android, sem internet")).ToList<ISystemEar>();
    }

    public async Task<string?> PrepareAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(33)) return "precisa do Android 13";
        if (_context.CheckSelfPermission(global::Android.Manifest.Permission.RecordAudio) != global::Android.Content.PM.Permission.Granted) return "o microfone ainda não foi liberado";
        if (_service != null) return null; // quem diz se serve é a prova
        if (!SpeechRecognizer.IsOnDeviceRecognitionAvailable(_context)) return "este celular não tem o que roda sem internet";
        var answer = new Support();
        _main.Post(() =>
        {
            try { Recognizer().CheckRecognitionSupport(Request(), _context.MainExecutor!, answer); }
            catch (Exception ex) { answer.Done.TrySetResult(ex.Message); }
        });
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(8));
        try { return await answer.Done.Task.WaitAsync(limit.Token); }
        catch (System.OperationCanceledException) when (!ct.IsCancellationRequested) { return "não respondeu"; }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("android33.0")]
    private SpeechRecognizer Recognizer() => _recognizer ??= (_service != null ? SpeechRecognizer.CreateSpeechRecognizer(_context, _service) : SpeechRecognizer.CreateOnDeviceSpeechRecognizer(_context))!;

    public ISystemListening Open(Action<string>? partial)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(33)) throw new InvalidOperationException("precisa do Android 13");
        // Sem rede, ele levaria uns 2 s para admitir.
        if (Online && (_context.GetSystemService(Context.ConnectivityService) as global::Android.Net.ConnectivityManager)?.ActiveNetwork == null) throw new InvalidOperationException("sem internet");
        return new Listening(this, partial);
    }

    [System.Diagnostics.Conditional("EMULADOR")]
    private static void Trace(string what) => global::Android.Util.Log.Info("sexta-ouvido", what); // só no aplicativo de teste

    private static Intent Request() => new Intent(RecognizerIntent.ActionRecognizeSpeech)
        .PutExtra(RecognizerIntent.ExtraLanguageModel, RecognizerIntent.LanguageModelFreeForm)!.PutExtra(RecognizerIntent.ExtraLanguage, Language)!
        .PutExtra(RecognizerIntent.ExtraPartialResults, true)!;

    [System.Runtime.Versioning.SupportedOSPlatform("android33.0")]
    private sealed class Listening : ISystemListening
    {
        /// <summary>Depois disto sem resposta, avisa que a fala acabou.</summary>
        private static readonly TimeSpan Nudge = TimeSpan.FromMilliseconds(500);
        private readonly AndroidEar _ear;
        private readonly Listener _listener;
        private readonly Channel<byte[]> _sound = Channel.CreateUnbounded<byte[]>(new() { SingleReader = true });

        public Listening(AndroidEar ear, Action<string>? partial)
        {
            _ear = ear;
            _listener = new Listener(partial);
            var pipe = ParcelFileDescriptor.CreatePipe()!;
            ear._main.Post(() =>
            {
                try
                {
                    var recognizer = ear.Recognizer();
                    recognizer.SetRecognitionListener(_listener);
                    var request = Request();
                    request.PutExtra(RecognizerIntent.ExtraAudioSource, pipe[0]);
                    request.PutExtra(RecognizerIntent.ExtraAudioSourceChannelCount, 1);
                    request.PutExtra(RecognizerIntent.ExtraAudioSourceEncoding, (int)global::Android.Media.Encoding.Pcm16bit);
                    request.PutExtra(RecognizerIntent.ExtraAudioSourceSamplingRate, 16000);
                    request.PutExtra(RecognizerIntent.ExtraEnableFormatting, RecognizerIntent.FormattingOptimizeQuality);
                    request.PutStringArrayListExtra(RecognizerIntent.ExtraBiasingStrings, [.. Expected]);
                    recognizer.StartListening(request);
                }
                catch (Exception ex) { _listener.Done.TrySetException(ex); }
            });
            _ = Task.Run(async () =>
            {
                try
                {
                    var to = new ParcelFileDescriptor.AutoCloseOutputStream(pipe[1]);
                    try { await foreach (var pcm in _sound.Reader.ReadAllAsync()) to.Write(pcm); }
                    finally { to.Close(); } // o Dispose do .NET não fecha: sem isto, ele espera mais som e nunca confirma a frase
                    Trace("som entregue");
                    if (await Task.WhenAny(_listener.Done.Task, Task.Delay(Nudge)) != _listener.Done.Task)
                        ear._main.Post(() => { try { if (!_listener.Done.Task.IsCompleted) ear._recognizer?.StopListening(); } catch (Exception) { } });
                }
                catch (Java.IO.IOException) { } // desistiu antes de ler tudo
                finally { try { await _listener.Done.Task.WaitAsync(TimeSpan.FromSeconds(10)); } catch (Exception) { } pipe[0].Close(); }
            });
        }

        public void Write(ReadOnlyMemory<byte> pcm) => _sound.Writer.TryWrite(pcm.ToArray());

        public async Task<string> FinishAsync(CancellationToken ct)
        {
            _sound.Writer.TryWrite(new byte[16000]); // meio segundo de silêncio: sem ele, a última palavra se perde
            _sound.Writer.TryComplete();
            try { return await _listener.Done.Task.WaitAsync(ct); }
            catch (System.OperationCanceledException) when (_listener.Last.Length > 0) { Cancel(); return _listener.Last; } // já tinha a frase; faltou só confirmar
            catch (System.OperationCanceledException) { Cancel(); throw; }
        }

        public void Cancel()
        {
            _sound.Writer.TryComplete();
            if (_listener.Done.TrySetCanceled()) _ear._main.Post(() => { try { _ear._recognizer?.Cancel(); } catch (Exception) { } });
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("android33.0")]
    private sealed class Support : Java.Lang.Object, IRecognitionSupportCallback
    {
        public TaskCompletionSource<string?> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void OnError(int error) => Done.TrySetResult($"erro {error}");
        public void OnSupportResult(RecognitionSupport support) => Done.TrySetResult(
            support.InstalledOnDeviceLanguages.Contains(Language) ? null
            : support.SupportedOnDeviceLanguages.Contains(Language) ? "falta baixar o português nas configurações de voz do Android" : "não tem português do Brasil");
    }

    private sealed class Listener(Action<string>? partial) : Java.Lang.Object, IRecognitionListener
    {
        public TaskCompletionSource<string> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>O que já tinha entendido, para quando ele não confirma.</summary>
        public string Last { get; private set; } = "";
        private static string Text(Bundle? results) => results?.GetStringArrayList(SpeechRecognizer.ResultsRecognition)?.FirstOrDefault()?.Trim() ?? "";
        public void OnResults(Bundle? results)
        {
            Trace($"final: {Text(results)}");
            Done.TrySetResult(Text(results) is { Length: > 0 } text ? text : Last);
        }
        public void OnError(SpeechRecognizerError error)
        {
            Trace($"erro {error}");
            if (error is SpeechRecognizerError.NoMatch or SpeechRecognizerError.SpeechTimeout || Last.Length > 0) Done.TrySetResult(Last);
            else Done.TrySetException(new InvalidOperationException($"erro {error}"));
        }
        public void OnPartialResults(Bundle? partialResults)
        {
            if (Done.Task.IsCompleted || Text(partialResults) is not { Length: > 0 } text) return;
            Last = text;
            Trace($"parcial: {text}");
            partial?.Invoke(text);
        }
        public void OnBeginningOfSpeech() => Trace("começou");
        public void OnBufferReceived(byte[]? buffer) { }
        public void OnEndOfSpeech() => Trace("fim da fala");
        public void OnEvent(int eventType, Bundle? @params) { }
        public void OnReadyForSpeech(Bundle? @params) { }
        public void OnRmsChanged(float rmsdB) { }
    }
}
