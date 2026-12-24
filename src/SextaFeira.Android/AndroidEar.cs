using Android.Content;
using Android.OS;
using Android.Speech;
using SextaFeira.Infrastructure.Voice;

namespace SextaFeira.Android;

/// <summary>
/// O reconhecimento de fala que vem no Android, só na versão que roda dentro do aparelho: o som não vai para a internet.
/// Recebe o áudio que a tela já gravou, então não disputa o microfone.
/// </summary>
public sealed class AndroidEar(Context context) : ISystemEar
{
    private const string Language = "pt-BR";
    private readonly Handler _main = new(Looper.MainLooper!); // o Android só aceita estas chamadas na thread da tela
    private readonly SemaphoreSlim _one = new(1, 1);
    private SpeechRecognizer? _recognizer;

    public async Task<string?> PrepareAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(33)) return "precisa do Android 13";
        if (!SpeechRecognizer.IsOnDeviceRecognitionAvailable(context)) return "este celular não tem o que roda sem internet";
        if (context.CheckSelfPermission(global::Android.Manifest.Permission.RecordAudio) != global::Android.Content.PM.Permission.Granted) return "o microfone ainda não foi liberado";
        var answer = new Support();
        _main.Post(() =>
        {
            try { (_recognizer ??= SpeechRecognizer.CreateOnDeviceSpeechRecognizer(context)).CheckRecognitionSupport(Request(), context.MainExecutor!, answer); }
            catch (Exception ex) { answer.Done.TrySetResult(ex.Message); }
        });
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(8));
        try { return await answer.Done.Task.WaitAsync(limit.Token); }
        catch (System.OperationCanceledException) when (!ct.IsCancellationRequested) { return "não respondeu"; }
    }

    public async Task<string> ListenAsync(ReadOnlyMemory<byte> pcm, CancellationToken ct)
    {
        await _one.WaitAsync(ct);
        try
        {
            var pipe = ParcelFileDescriptor.CreatePipe()!;
            var listener = new Listener();
            _main.Post(() =>
            {
                try
                {
                    _recognizer!.SetRecognitionListener(listener);
                    var request = Request();
                    if (OperatingSystem.IsAndroidVersionAtLeast(33))
                    {
                        request.PutExtra(RecognizerIntent.ExtraAudioSource, pipe[0]);
                        request.PutExtra(RecognizerIntent.ExtraAudioSourceChannelCount, 1);
                        request.PutExtra(RecognizerIntent.ExtraAudioSourceEncoding, (int)global::Android.Media.Encoding.Pcm16bit);
                        request.PutExtra(RecognizerIntent.ExtraAudioSourceSamplingRate, 16000);
                    }
                    _recognizer.StartListening(request);
                }
                catch (Exception ex) { listener.Done.TrySetException(ex); }
            });
            _ = Task.Run(() =>
            {
                try
                {
                    using var to = new ParcelFileDescriptor.AutoCloseOutputStream(pipe[1]);
                    to.Write(pcm.ToArray());
                    to.Write(new byte[16000]); // meio segundo de silêncio: sem ele, a última palavra se perde
                }
                catch (Java.IO.IOException) { } // desistiu antes de ler tudo
            }, CancellationToken.None);
            try { return await listener.Done.Task.WaitAsync(ct); }
            catch (System.OperationCanceledException) { _main.Post(() => _recognizer?.Cancel()); throw; }
            finally { pipe[0].Close(); }
        }
        finally { _one.Release(); }
    }

    private static Intent Request() => new Intent(RecognizerIntent.ActionRecognizeSpeech)
        .PutExtra(RecognizerIntent.ExtraLanguageModel, RecognizerIntent.LanguageModelFreeForm)!.PutExtra(RecognizerIntent.ExtraLanguage, Language)!;

    [System.Runtime.Versioning.SupportedOSPlatform("android33.0")]
    private sealed class Support : Java.Lang.Object, IRecognitionSupportCallback
    {
        public TaskCompletionSource<string?> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void OnError(int error) => Done.TrySetResult($"erro {error}");
        public void OnSupportResult(RecognitionSupport support) => Done.TrySetResult(
            support.InstalledOnDeviceLanguages.Contains(Language) ? null
            : support.SupportedOnDeviceLanguages.Contains(Language) ? "falta baixar o português nas configurações de voz do Android" : "não tem português do Brasil");
    }

    private sealed class Listener : Java.Lang.Object, IRecognitionListener
    {
        public TaskCompletionSource<string> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void OnResults(Bundle? results) => Done.TrySetResult(results?.GetStringArrayList(SpeechRecognizer.ResultsRecognition)?.FirstOrDefault() ?? "");
        public void OnError(SpeechRecognizerError error)
        {
            if (error is SpeechRecognizerError.NoMatch or SpeechRecognizerError.SpeechTimeout) Done.TrySetResult("");
            else Done.TrySetException(new InvalidOperationException($"erro {error}"));
        }
        public void OnBeginningOfSpeech() { }
        public void OnBufferReceived(byte[]? buffer) { }
        public void OnEndOfSpeech() { }
        public void OnEvent(int eventType, Bundle? @params) { }
        public void OnPartialResults(Bundle? partialResults) { }
        public void OnReadyForSpeech(Bundle? @params) { }
        public void OnRmsChanged(float rmsdB) { }
    }
}
