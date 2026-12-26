using System.Text.Json;
using Android.Graphics;
using Android.Media;
using Android.Views;
using Android.Webkit;
using Android.Widget;
using SextaFeira.Application.Agent.Pages;
using SextaFeira.Domain.Agent;

namespace SextaFeira.Android;

/// <summary>
/// A janela de navegador do aplicativo: um segundo navegador do Android por cima da esfera, no espaço que a tela reservou.
/// Não conversa com o aplicativo: só recebe o endereço e o código das ordens.
/// </summary>
public sealed class PageWebView(MainActivity activity, FrameLayout root) : IPageShell
{
    private WebView? _web;
    private (double X, double Y, double Width, double Height) _place;

    public PageView View { get; private set; } = new(false);
    public event Action<PageView>? Changed;

    public Task OpenAsync(string url, CancellationToken ct) => OnScreen(() =>
    {
        if (_web == null) Create();
        Release();
        Tell(View with { Open = true, Url = url, Title = "", Loading = true });
        _web!.LoadUrl(url);
        if (HasPlayer) activity.AskNotice();
        return true;
    }, ct);

    public async Task<string?> EvalAsync(string script, CancellationToken ct)
    {
        var said = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        activity.RunOnUiThread(() => { if (_web == null) said.TrySetResult(null); else _web.EvaluateJavascript(script, new Answer(said)); });
        try { return await said.Task.WaitAsync(TimeSpan.FromSeconds(8), ct); }
        catch (TimeoutException) { return null; }
    }

    public Task<bool> BackAsync(CancellationToken ct) => OnScreen(() =>
    {
        if (_web?.CanGoBack() != true) return false;
        _web.GoBack();
        return true;
    }, ct);

    public void Resize(bool wide) => Tell(View with { Wide = wide });

    public void Place(double x, double y, double width, double height) => activity.RunOnUiThread(() => { _place = (x, y, width, height); Fit(); });

    public void Close() => activity.RunOnUiThread(() =>
    {
        if (_web == null) return;
        root.RemoveView(_web);
        _web.Destroy();
        _web = null;
        Release();
        Tell(new(false));
    });

    /// <summary>Falso se não há página aberta.</summary>
    public bool GoBack()
    {
        if (_web == null) return false;
        if (_web.CanGoBack()) _web.GoBack(); else Close();
        return true;
    }

    public void Pause() => _web?.OnPause();
    public void Resume() => _web?.OnResume();

    /// <summary>O player do Spotify está aberto nesta janela.</summary>
    public bool HasPlayer => View.Open && PageRules.Player(View.Url);
    /// <summary>Pausada a pedido da pessoa.</summary>
    public bool Held { get; private set; }
    /// <summary>Como quando chega uma ligação: o aplicativo pede a vez do som, e o navegador pausa sozinho. Ao devolver, a música volta.</summary>
    public void Hold() { if (_web != null && !Held) Held = Audio.RequestAudioFocus(Turns) == AudioFocusRequest.Granted; }
    public void Release() { if (!Held) return; Held = false; Audio.AbandonAudioFocusRequest(Turns); }

    private AudioManager Audio => (AudioManager)activity.GetSystemService(global::Android.Content.Context.AudioService)!;
    private AudioFocusRequestClass? _asking;
    private AudioFocusRequestClass Turns => _asking ??= new AudioFocusRequestClass.Builder(AudioFocus.GainTransient).SetOnAudioFocusChangeListener(new Turn(this)).Build()!;

    /// <summary>A pessoa deu o play na página, ou outro aplicativo tocou: a pausa acabou.</summary>
    private sealed class Turn(PageWebView window) : Java.Lang.Object, AudioManager.IOnAudioFocusChangeListener { public void OnAudioFocusChange(AudioFocus focusChange) { if (focusChange < 0) window.Held = false; } }

    private void Create()
    {
        _web = new WebView(activity);
        var s = _web.Settings;
        s.JavaScriptEnabled = true;
        s.DomStorageEnabled = true;
        s.AllowFileAccess = false;
        s.AllowContentAccess = false;
        s.SetGeolocationEnabled(false);
        s.MixedContentMode = MixedContentHandling.NeverAllow;
        s.UseWideViewPort = true;
        s.LoadWithOverviewMode = true;
        s.SetSupportZoom(true);
        s.BuiltInZoomControls = true;
        s.DisplayZoomControls = false;
        s.MediaPlaybackRequiresUserGesture = false; // "clica no play" por voz não conta como toque
        _web.SetWebViewClient(new Navigation(this));
        _web.SetWebChromeClient(new Titles(this));
        _web.Visibility = ViewStates.Invisible; // até a tela dizer onde
        root.AddView(_web, new FrameLayout.LayoutParams(1, 1));
        Fit();
    }

    private void Fit()
    {
        if (_web == null) return;
        var (x, y, width, height) = _place;
        if (width < 40 || height < 40) { _web.Visibility = ViewStates.Invisible; return; }
        var d = activity.Resources!.DisplayMetrics!.Density;
        _web.LayoutParameters = new FrameLayout.LayoutParams((int)(width * d), (int)(height * d)) { LeftMargin = (int)(x * d), TopMargin = (int)(y * d) };
        _web.Visibility = ViewStates.Visible;
    }

    private void Tell(PageView view) { if (view == View) return; View = view; Changed?.Invoke(view); }

    private Task<bool> OnScreen(Func<bool> work, CancellationToken ct)
    {
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        activity.RunOnUiThread(() => { try { done.TrySetResult(work()); } catch (Exception ex) { done.TrySetException(ex); } });
        return done.Task.WaitAsync(ct);
    }

    private sealed class Answer(TaskCompletionSource<string?> said) : Java.Lang.Object, IValueCallback
    {
        public void OnReceiveValue(Java.Lang.Object? value)
        {
            // Vem como JSON: o texto que o código devolveu chega entre aspas.
            try { said.TrySetResult(value?.ToString() is { } json && json != "null" ? JsonSerializer.Deserialize<string>(json) : null); }
            catch (JsonException) { said.TrySetResult(null); }
        }
    }

    private sealed class Titles(PageWebView window) : WebChromeClient
    {
        /// <summary>Nem câmera, nem microfone. Só o áudio protegido, e só para o Spotify: sem ele, o player não toca.</summary>
        public override void OnPermissionRequest(PermissionRequest? request)
        {
            if (request?.GetResources() is [PermissionRequest.ResourceProtectedMediaId] && request.Origin is { Scheme: "https", Host: "open.spotify.com" }) request.Grant([PermissionRequest.ResourceProtectedMediaId]);
            else request?.Deny();
        }

        public override void OnReceivedTitle(WebView? view, string? title) { if (view == window._web) window.Tell(window.View with { Title = title ?? "" }); }
    }

    private sealed class Navigation(PageWebView window) : WebViewClient
    {
        /// <summary>Só páginas seguras. Endereços que abririam outro aplicativo (intent:, market:) não saem daqui.</summary>
        public override bool ShouldOverrideUrlLoading(WebView? view, IWebResourceRequest? request)
        {
            var url = request?.Url?.ToString() ?? "";
            if (request!.IsForMainFrame && PageRules.Instead(url) is { } other) { view!.LoadUrl(other); return true; }
            if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return false;
            if (request.IsForMainFrame && url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) view!.LoadUrl("https://" + url[7..]);
            return true;
        }

        public override void OnPageStarted(WebView? view, string? url, Bitmap? favicon) { if (view == window._web) window.Tell(window.View with { Url = url ?? "", Loading = true }); }
        public override void OnPageFinished(WebView? view, string? url) { if (view == window._web) window.Tell(window.View with { Url = url ?? "", Title = view?.Title ?? "", Loading = false }); }
        public override void DoUpdateVisitedHistory(WebView? view, string? url, bool isReload) { if (view == window._web) window.Tell(window.View with { Url = url ?? "" }); }

        /// <summary>A página gastou a memória e caiu: fecha só a janela, não o aplicativo.</summary>
        public override bool OnRenderProcessGone(WebView? view, RenderProcessGoneDetail? detail) { window.Close(); return true; }
    }
}
