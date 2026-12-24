using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.Net;
using Android.OS;
using Android.Views;
using Android.Webkit;
using Android.Widget;
using Java.Interop;
using SextaFeira.Infrastructure.Voice;
using ClipboardManager = Android.Content.ClipboardManager;
using Uri = Android.Net.Uri;

namespace SextaFeira.Android;

/// <summary>A casca do aplicativo: mostra a mesma tela da web e liga ela ao cérebro que roda aqui.</summary>
[Activity(Label = "Sexta-feira", MainLauncher = true, Exported = true, LaunchMode = LaunchMode.SingleTask, WindowSoftInputMode = SoftInput.AdjustResize,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.KeyboardHidden | ConfigChanges.Keyboard | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public sealed class MainActivity : Activity, IPhone
{
    private const string Origin = "https://" + ScreenFiles.Host; // domínio reservado pelo Google para isto; nada sai do aparelho
    private const string InstallResult = "br.com.sextafeira.app.INSTALACAO";
    private Task<AppSession> _session = null!;
    private WebView? _web;
    private WebMessagePort? _port;
    private FrameLayout _root = null!;
    private InstallAnswer _installAnswer = null!;

    protected override void OnCreate(Bundle? saved)
    {
        base.OnCreate(saved);
        _root = new FrameLayout(this);
        _root.SetBackgroundColor(Color.ParseColor("#040814"));
        _root.SetOnApplyWindowInsetsListener(new Insets());
        SetContentView(_root);
        var files = FilesDir!.AbsolutePath; // pasta interna: só o aplicativo lê, e o modelo carrega mais rápido
        var programs = ApplicationInfo!.NativeLibraryDir!;
        SystemEar = new AndroidEar(ApplicationContext!);
        SystemVoice = new AndroidVoice(ApplicationContext!);
        // Fora da thread da tela: montar o cérebro ali congelava o aplicativo por segundos na abertura.
        _session = Task.Run(() =>
        {
            var brain = new Brain(System.IO.Path.Combine(files, "dados"), System.IO.Path.Combine(files, "modelos"), programs, new PhoneVault());
            return new AppSession(brain, this, text => RunOnUiThread(() => _port?.PostMessage(new WebMessage(text))));
        });
        _installAnswer = new InstallAnswer(this);
        if (OperatingSystem.IsAndroidVersionAtLeast(33)) RegisterReceiver(_installAnswer, new IntentFilter(InstallResult), ReceiverFlags.NotExported);
#pragma warning disable CA1416 // antes do Android 13 não existe essa opção; a permissão interna faz o mesmo papel
        else RegisterReceiver(_installAnswer, new IntentFilter(InstallResult), PackageName + ".INTERNO", null);
#pragma warning restore CA1416
        ShowScreen();
        _ = Task.Run(async () => await (await _session).StartAsync());
    }

    protected override void OnResume() { base.OnResume(); _web?.OnResume(); _ = Task.Run(async () => (await _session).Resumed()); }
    protected override void OnPause() { _web?.OnPause(); base.OnPause(); }

    /// <summary>O Android avisa que vai fechar aplicativos: solta o que é extra antes.</summary>
    public override void OnTrimMemory(TrimMemory level)
    {
        base.OnTrimMemory(level);
        if (_session?.IsCompletedSuccessfully == true) _ = Task.Run(_session.Result.FreeMemory);
    }

    protected override void OnDestroy()
    {
        UnregisterReceiver(_installAnswer);
        if (_session.IsCompletedSuccessfully) _session.Result.Dispose(); // o modelo ocupa mais de 1 GB: não fica para trás
        _web?.Destroy();
        base.OnDestroy();
    }

    // ── Tela ──────────────────────────────────────────────────

    private void ShowScreen()
    {
        _web = new WebView(this);
        _web.SetBackgroundColor(Color.ParseColor("#040814"));
        var s = _web.Settings;
        s.JavaScriptEnabled = true;
        s.DomStorageEnabled = true;
        s.AllowFileAccess = false;
        s.AllowContentAccess = false;
        s.SetGeolocationEnabled(false);
        s.MediaPlaybackRequiresUserGesture = false; // ela responde por voz sem precisar de um toque a cada vez
        s.UserAgentString += $" SextaFeiraApp/{Version}";
        _web.SetWebViewClient(new ScreenFiles(this));
        _web.SetWebChromeClient(new Devices(this));
        _root.AddView(_web, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        _web.LoadUrl(Origin + "/index.html");
    }

    /// <summary>Entrega à página uma porta só dela: nenhum outro site consegue falar com o aplicativo.</summary>
    private void Connect()
    {
        var ports = _web!.CreateWebMessageChannel()!;
        _port = ports[0];
        _port.SetWebMessageCallback(new Messages(text => _ = Task.Run(async () => await (await _session).ReceiveAsync(text))));
        _web.PostWebMessage(new WebMessage("sexta", [ports[1]]), Uri.Parse(Origin)!);
    }

    private sealed class Messages(Action<string> received) : WebMessagePort.WebMessageCallback
    {
        public override void OnMessage(WebMessagePort? port, WebMessage? message) { if (message?.Data is { } text) received(text); }
    }

    /// <summary>Serve a tela de dentro do APK. Qualquer outro endereço abre no navegador do celular.</summary>
    private sealed class ScreenFiles(MainActivity activity) : WebViewClient
    {
        public const string Host = "appassets.androidplatform.net";

        public override WebResourceResponse? ShouldInterceptRequest(WebView? view, IWebResourceRequest? request)
        {
            if (request?.Url is not { } url || url.Host != Host) return null;
            var path = (url.Path ?? "").TrimStart('/');
            var headers = new Dictionary<string, string> { ["Content-Security-Policy"] = AppSession.PagePolicy, ["Cache-Control"] = "no-store" };
            var type = TypeOf(path);
            try { return new WebResourceResponse(type, type.StartsWith("text/", StringComparison.Ordinal) ? "utf-8" : null, 200, "OK", headers, activity.Assets!.Open("tela/" + path)); }
            catch (Java.IO.IOException) { return new WebResourceResponse("text/plain", "utf-8", 404, "Not Found", headers, new MemoryStream()); }
        }

        private static string TypeOf(string path) => System.IO.Path.GetExtension(path) switch
        {
            ".html" => "text/html", ".js" or ".mjs" => "text/javascript", ".css" => "text/css", ".svg" => "image/svg+xml", ".png" => "image/png", ".wasm" => "application/wasm", _ => "application/octet-stream",
        };

        public override bool ShouldOverrideUrlLoading(WebView? view, IWebResourceRequest? request)
        {
            if (request?.Url?.ToString() is { } url) activity.Open(url);
            return true;
        }

        public override void OnPageFinished(WebView? view, string? url) { if (url?.StartsWith(Origin, StringComparison.Ordinal) == true) activity.Connect(); }

        /// <summary>Faltou memória e o Android fechou a tela, não o cérebro: abre a tela de novo e a conversa continua.</summary>
        public override bool OnRenderProcessGone(WebView? view, RenderProcessGoneDetail? detail)
        {
            activity._port = null;
            activity._root.RemoveAllViews();
            view?.Destroy();
            activity.ShowScreen();
            return true;
        }
    }

    // ── Microfone e câmera ─────────────────────────────────────────────

    private const int AskDevice = 1;
    private PermissionRequest? _waitingDevice;

    /// <summary>Só a nossa página recebe o microfone (para ouvir) ou a câmera (para ler o QR code), um por vez, e só com a permissão dada no Android.</summary>
    private sealed class Devices(MainActivity activity) : WebChromeClient
    {
        public override void OnPermissionRequest(PermissionRequest? request) => activity.RunOnUiThread(() =>
        {
            if (request == null) return;
            var needed = request.GetResources() switch
            {
                [PermissionRequest.ResourceAudioCapture] => global::Android.Manifest.Permission.RecordAudio,
                [PermissionRequest.ResourceVideoCapture] => global::Android.Manifest.Permission.Camera,
                _ => null,
            };
            if (request.Origin?.Host != ScreenFiles.Host || needed == null) { request.Deny(); return; }
            if (activity.CheckSelfPermission(needed) == Permission.Granted) { request.Grant(request.GetResources()); return; }
            activity._waitingDevice?.Deny();
            activity._waitingDevice = request;
            activity.RequestPermissions([needed], AskDevice);
        });
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        if (requestCode != AskDevice || _waitingDevice is not { } request) return;
        _waitingDevice = null;
        if (grantResults is [Permission.Granted]) request.Grant(request.GetResources()); else request.Deny();
    }

    /// <summary>A partir do Android 15 a tela vai até as bordas: sem isto, o teclado cobriria o campo de texto.</summary>
    private sealed class Insets : Java.Lang.Object, View.IOnApplyWindowInsetsListener
    {
        public WindowInsets OnApplyWindowInsets(View v, WindowInsets insets)
        {
            var i = insets.GetInsets(WindowInsets.Type.SystemBars() | WindowInsets.Type.Ime() | WindowInsets.Type.DisplayCutout());
            v.SetPadding(i.Left, i.Top, i.Right, i.Bottom);
            return WindowInsets.Consumed!;
        }
    }

    // ── O que a sessão pede ao aparelho ───────────────────────

    public string Version => PackageManager!.GetPackageInfo(PackageName!, 0)!.VersionName!;
    string IPhone.Name => $"{Build.Manufacturer} {Build.Model}, Android {Build.VERSION.Release}";
    public string UpdateFolder => System.IO.Path.Combine(CacheDir!.AbsolutePath, "atualizacao");
    public bool UnmeteredNetwork => GetSystemService(ConnectivityService) is ConnectivityManager { IsActiveNetworkMetered: false };
    public long FreeDisk => new StatFs(FilesDir!.AbsolutePath).AvailableBytes;

    public ISystemEar? SystemEar { get; private set; }
    public ISystemVoice? SystemVoice { get; private set; }

    public IReadOnlyList<PhoneExit> Exits
    {
        get
        {
            try
            {
                return ((ActivityManager)GetSystemService(ActivityService)!).GetHistoricalProcessExitReasons(PackageName, 0, 10).Where(e => e.ProcessName == PackageName).Select(e =>
                {
                    var reason = (ApplicationExitInfoReason)e.Reason;
                    var inUse = (int)e.Importance <= (int)Importance.Visible; // escondido, o Android fecha para dar memória a outros: é o normal dele
                    var fault = reason is ApplicationExitInfoReason.Crash or ApplicationExitInfoReason.CrashNative or ApplicationExitInfoReason.Anr or ApplicationExitInfoReason.InitializationFailure
                        || inUse && reason is ApplicationExitInfoReason.LowMemory or ApplicationExitInfoReason.ExcessiveResourceUsage;
                    return new PhoneExit(DateTime.UnixEpoch.AddMilliseconds(e.Timestamp), $"{reason}{(inUse ? "" : ", em segundo plano")}", fault, e.Rss / 1000);
                }).ToList();
            }
            catch (Exception ex) when (ex is Java.Lang.Exception or NullReferenceException) { return []; }
        }
    }

    public long FreeMemoryMb
    {
        get
        {
            var info = new ActivityManager.MemoryInfo();
            ((ActivityManager)GetSystemService(ActivityService)!).GetMemoryInfo(info);
            return info.AvailMem / 1_000_000;
        }
    }

    public long MemoryOfMb(int? process)
    {
        try
        {
            var line = File.ReadLines($"/proc/{process}/status").FirstOrDefault(l => l.StartsWith("VmRSS:"));
            return line == null ? 0 : long.Parse(new string(line.Where(char.IsDigit).ToArray())) / 1000;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException) { return 0; }
    }

    public void KeepAwake(bool on) => RunOnUiThread(() =>
    {
        if (on) Window!.AddFlags(WindowManagerFlags.KeepScreenOn); else Window!.ClearFlags(WindowManagerFlags.KeepScreenOn);
    });

    public void Copy(string text) => RunOnUiThread(() =>
        ((ClipboardManager)GetSystemService(ClipboardService)!).PrimaryClip = ClipData.NewPlainText("Medidas da Sexta-feira", text));

    /// <summary>Só páginas https, e quem abre é o navegador do celular.</summary>
    public void Open(string url) => RunOnUiThread(() =>
    {
        if (!System.Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != System.Uri.UriSchemeHttps) return;
        try { StartActivity(new Intent(Intent.ActionView, Uri.Parse(uri.AbsoluteUri))); }
        catch (ActivityNotFoundException) { }
    });

    // ── Atualização ───────────────────────────────────────────

    /// <summary>Quem instala é o Android. Ele confere a assinatura, e na primeira vez pede a confirmação da pessoa.</summary>
    public void Install(string package)
    {
        var installer = PackageManager!.PackageInstaller;
        var options = new PackageInstaller.SessionParams(PackageInstallMode.FullInstall);
        options.SetAppPackageName(PackageName);
        if (OperatingSystem.IsAndroidVersionAtLeast(31)) options.SetRequireUserAction((int)PackageInstallUserAction.NotRequired);
        using var session = installer.OpenSession(installer.CreateSession(options));
        using (var from = File.OpenRead(package))
        using (var to = session.OpenWrite("SextaFeira.apk", 0, from.Length))
        {
            from.CopyTo(to);
            session.Fsync(to);
        }
        var back = new Intent(InstallResult).SetPackage(PackageName);
        var flags = PendingIntentFlags.UpdateCurrent | (OperatingSystem.IsAndroidVersionAtLeast(31) ? PendingIntentFlags.Mutable : 0);
        session.Commit(PendingIntent.GetBroadcast(this, 0, back, flags)!.IntentSender);
    }

    /// <summary>Recebe do Android o andamento da instalação. Não é exportado: outro aplicativo não consegue se passar por ele.</summary>
    private sealed class InstallAnswer(MainActivity activity) : BroadcastReceiver
    {
        public override void OnReceive(Context? context, Intent? intent)
        {
            if (intent == null) return;
            var status = intent.GetIntExtra(PackageInstaller.ExtraStatus, -999);
            if (status == (int)PackageInstallStatus.PendingUserAction)
            {
                var ask = OperatingSystem.IsAndroidVersionAtLeast(33)
                    ? intent.GetParcelableExtra(Intent.ExtraIntent, Java.Lang.Class.FromType(typeof(Intent))) as Intent
#pragma warning disable CA1422
                    : intent.GetParcelableExtra(Intent.ExtraIntent) as Intent;
#pragma warning restore CA1422
                if (ask != null) activity.StartActivity(ask);
            }
            else if (status != (int)PackageInstallStatus.Success)
                activity._session.Result.InstallFailed(status == (int)PackageInstallStatus.FailureAborted ? "Atualização cancelada. Dá para tocar em Atualizar quando quiser."
                    : $"O Android recusou a atualização: {intent.GetStringExtra(PackageInstaller.ExtraStatusMessage)}");
        }
    }
}
