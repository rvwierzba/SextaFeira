using Android.Content;
using Android.OS;
using Android.Speech.Tts;
using SextaFeira.Infrastructure.Voice;
using Voice = Android.Speech.Tts.Voice;

namespace SextaFeira.Android;

/// <summary>A voz do Google que vem no Android. Só usa as que falam sem internet: o texto não sai do celular.</summary>
public sealed class AndroidVoice(Context context) : ISystemVoice
{
    private const string Google = "com.google.android.tts";
    // As femininas brasileiras, na ordem de preferência; o nome é a única pista que o Android dá.
    private static readonly string[] Preferred = ["afs", "pte"];
    private readonly SemaphoreSlim _one = new(1, 1);
    private TextToSpeech? _tts;

    public async Task<byte[]?> SpeakAsync(string text, string language, CancellationToken ct)
    {
        await _one.WaitAsync(ct);
        var file = new Java.IO.File(context.CacheDir, "voz.wav");
        try
        {
            var tts = _tts ??= await StartAsync(ct);
            if (tts == null || Pick(tts, language) is not { } voice || tts.SetVoice(voice) != OperationResult.Success) return null;
            var done = new Progress();
            tts.SetOnUtteranceProgressListener(done);
            if (tts.SynthesizeToFile(text, new Bundle(), file, Guid.NewGuid().ToString("N")) != OperationResult.Success) return null;
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(10));
            try { return await done.Ended.Task.WaitAsync(limit.Token) ? await File.ReadAllBytesAsync(file.AbsolutePath, ct) : null; }
            catch (System.OperationCanceledException) { tts.Stop(); if (ct.IsCancellationRequested) throw; return null; }
        }
        finally { file.Delete(); _one.Release(); }
    }

    public bool OpenInstaller()
    {
        try
        {
            context.StartActivity(new Intent(TextToSpeech.Engine.ActionInstallTtsData).SetPackage(Google).AddFlags(ActivityFlags.NewTask));
            return true;
        }
        catch (ActivityNotFoundException) { return false; }
    }

    private async Task<TextToSpeech?> StartAsync(CancellationToken ct)
    {
        var ready = new Ready();
        var tts = new TextToSpeech(context, ready, Google);
        try { if (await ready.Done.Task.WaitAsync(TimeSpan.FromSeconds(8), ct) && tts.DefaultEngine != null) return tts; }
        catch (TimeoutException) { }
        tts.Shutdown();
        return null;
    }

    private static Voice? Pick(TextToSpeech tts, string language)
    {
        var fits = (tts.Voices ?? []).Where(v => v.Locale?.Language == language && !v.IsNetworkConnectionRequired && v.Features?.Contains(TextToSpeech.Engine.KeyFeatureNotInstalled) != true).ToList();
        if (language == "pt") fits = [.. fits.Where(v => v.Locale?.Country == "BR")];
        return fits.OrderBy(v => Array.FindIndex(Preferred, p => v.Name?.Contains(p) == true) is >= 0 and var i ? i : Preferred.Length).ThenByDescending(v => (int)v.Quality).FirstOrDefault();
    }

    private sealed class Ready : Java.Lang.Object, TextToSpeech.IOnInitListener
    {
        public readonly TaskCompletionSource<bool> Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void OnInit(OperationResult status) => Done.TrySetResult(status == OperationResult.Success);
    }

    private sealed class Progress : UtteranceProgressListener
    {
        public readonly TaskCompletionSource<bool> Ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override void OnStart(string? id) { }
        public override void OnDone(string? id) => Ended.TrySetResult(true);
        [Obsolete] public override void OnError(string? id) => Ended.TrySetResult(false);
    }
}
