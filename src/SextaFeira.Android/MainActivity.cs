using System.Globalization;
using System.Text;
using System.Threading.Channels;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.OS;
using Android.Text;
using Android.Views;
using Android.Views.InputMethods;
using Android.Widget;
using SextaFeira.Application.Agent;
using Stopwatch = System.Diagnostics.Stopwatch;
using ClipboardManager = Android.Content.ClipboardManager;

namespace SextaFeira.Android;

/// <summary>Primeira versão: baixa o modelo, conversa por escrito e mostra a velocidade de verdade neste celular.</summary>
[Activity(Label = "Sexta-feira", MainLauncher = true, Exported = true, LaunchMode = LaunchMode.SingleTask, WindowSoftInputMode = SoftInput.AdjustResize,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.KeyboardHidden | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize)]
public sealed class MainActivity : Activity
{
    private static readonly CultureInfo Br = new("pt-BR");
    private static readonly Color Background = Color.ParseColor("#040814"), Mine = Color.ParseColor("#0B3A5C"), Hers = Color.ParseColor("#101A2E"),
        Text = Color.ParseColor("#E8F4FF"), Dim = Color.ParseColor("#9DB4CC"), Accent = Color.ParseColor("#00F0FF");

    private readonly CancellationTokenSource _life = new();
    private readonly StringBuilder _report = new();
    private CancellationTokenSource? _turn;
    private Brain _brain = null!;
    private LinearLayout _messages = null!;
    private ScrollView _scroll = null!;
    private TextView _status = null!;
    private ProgressBar _progress = null!;
    private Button _main = null!, _send = null!;
    private EditText _input = null!;
    private Task _ahead = Task.CompletedTask;

    protected override void OnCreate(Bundle? saved)
    {
        base.OnCreate(saved);
        var files = FilesDir!.AbsolutePath; // pasta interna: só o aplicativo lê, e o modelo carrega mais rápido
        _brain = new Brain(System.IO.Path.Combine(files, "dados"), System.IO.Path.Combine(files, "modelos"), ApplicationInfo!.NativeLibraryDir!);
        BuildScreen();
        if (_brain.ModelReady) _ = LoadAsync();
        else AskToDownload(null);
    }

    protected override void OnDestroy()
    {
        _life.Cancel();
        _brain.Dispose(); // o modelo ocupa mais de 1 GB: não fica para trás
        base.OnDestroy();
    }

    // ── Modelo ────────────────────────────────────────────────

    private void AskToDownload(string? problem)
    {
        var have = Infrastructure.Engines.ModelDownloader.Downloaded(Brain.Model, _brain.ModelFolder);
        Status($"{(problem == null ? "" : problem + "\n\n")}Para funcionar sozinha neste celular, preciso baixar o modelo de linguagem uma vez: {Gb(Brain.Model.Size - have)}. Prefira o Wi-Fi.");
        MainButton(have > 0 ? "Continuar o download" : "Baixar o modelo", () => _ = DownloadAsync());
    }

    private async Task DownloadAsync()
    {
        _main.Visibility = ViewStates.Gone;
        var missing = Brain.Model.Size - Infrastructure.Engines.ModelDownloader.Downloaded(Brain.Model, _brain.ModelFolder);
        var free = new StatFs(FilesDir!.AbsolutePath).AvailableBytes;
        if (free < missing + 300_000_000) { AskToDownload($"Falta espaço: tem {Gb(free)} livre."); return; }

        Window!.AddFlags(WindowManagerFlags.KeepScreenOn);
        _progress.Visibility = ViewStates.Visible;
        var watch = Stopwatch.StartNew();
        long first = -1;
        var progress = new Progress<long>(done =>
        {
            if (first < 0) first = done;
            var speed = (done - first) / Math.Max(1, watch.Elapsed.TotalSeconds);
            _progress.Progress = (int)(done * 1000 / Brain.Model.Size);
            Status(done >= Brain.Model.Size ? "Conferindo o arquivo..."
                : $"Baixando o modelo: {Gb(done)} de {Gb(Brain.Model.Size)}{(speed > 0 ? $", {(speed / 1e6).ToString("0.0", Br)} MB/s" : "")}. Deixe o aplicativo aberto.");
        });
        try
        {
            await Task.Run(() => _brain.DownloadAsync(progress, _life.Token));
            await LoadAsync();
        }
        catch (System.OperationCanceledException) { }
        catch (Exception ex) { Note("download", ex); AskToDownload(ex is IOException or InvalidDataException ? ex.Message : "Não consegui baixar."); }
        finally { Window!.ClearFlags(WindowManagerFlags.KeepScreenOn); _progress.Visibility = ViewStates.Gone; }
    }

    private async Task LoadAsync()
    {
        _main.Visibility = ViewStates.Gone;
        Status("Carregando o modelo...");
        try
        {
            var watch = Stopwatch.StartNew();
            var before = FreeMemory();
            await Task.Run(() => _brain.StartAsync(_life.Token));
            _report.AppendLine($"Sexta-feira 0.1.0, {Build.Manufacturer} {Build.Model}, Android {Build.VERSION.Release}")
                .AppendLine($"núcleos: {_brain.Cores.Threads} (máscara {_brain.Cores.Mask}); modelo {Brain.Model.Name}")
                .AppendLine($"carregar: {Seconds(_brain.LoadTime)}")
                .AppendLine($"memória livre: {before} MB antes, {FreeMemory()} MB depois; motor usando {ServerMemory()} MB");
            _input.Enabled = _send.Enabled = true; // já dá para escrever; a resposta sai quando a leitura acabar
            Status("Lendo as instruções. É só na abertura, e pode levar um minuto.");
            _ahead = Task.Run(() => _brain.ReadAheadAsync(_life.Token));
            await _ahead;
            _report.AppendLine($"ler as instruções: {Seconds(watch.Elapsed - _brain.LoadTime)}");
            Status($"Pronta em {Seconds(watch.Elapsed)}. O modelo roda neste celular.");
        }
        catch (System.OperationCanceledException) { }
        catch (Exception ex)
        {
            Note("carregar", ex);
            Status("O modelo não carregou. Toque em \"Copiar medidas\" e me mande o texto: ele diz o motivo.");
            MainButton("Tentar de novo", () => _ = LoadAsync());
        }
    }

    // ── Conversa ──────────────────────────────────────────────

    private async Task SendAsync()
    {
        if (_turn != null) { _turn.Cancel(); return; } // o botão vira "Parar" durante a resposta
        var said = _input.Text?.Trim() ?? "";
        if (said.Length == 0) return;
        _input.Text = "";
        Bubble(said, mine: true);
        var answer = Bubble("…", mine: false);
        _send.Text = "Parar";
        _turn = CancellationTokenSource.CreateLinkedTokenSource(_life.Token);
        var (watch, first, text, used) = (Stopwatch.StartNew(), -1.0, new StringBuilder(), new List<string>());
        try
        {
            var ct = _turn.Token;
            await _ahead; // a leitura adiantada termina logo e deixa esta resposta mais rápida
            // O cérebro trabalha fora da linha da tela, que só mostra o que chega.
            var events = Channel.CreateUnbounded<AgentEvent>();
            _ = Task.Run(async () =>
            {
                try
                {
                    await foreach (var e in _brain.AskAsync(said, ct)) events.Writer.TryWrite(e);
                    events.Writer.Complete();
                }
                catch (Exception ex) { events.Writer.Complete(ex); }
            });
            await foreach (var e in events.Reader.ReadAllAsync())
                switch (e)
                {
                    case AgentTextDelta d:
                        if (first < 0) first = watch.Elapsed.TotalSeconds;
                        text.Append(d.Text);
                        answer.Text = text.ToString();
                        ScrollDown();
                        break;
                    case AgentToolStarted t: used.Add(t.Name); break;
                    case AgentStatus s when text.Length == 0: answer.Text = s.Detail; break;
                    case AgentTurnCompleted done when text.Length == 0: answer.Text = done.Text; break;
                    case AgentShow show: Open(show.Url); break;
                }
            Measure(first, watch.Elapsed, used);
            _ahead = Task.Run(async () => { try { await _brain.ReadAheadAsync(_life.Token); } catch (Exception) { } });
        }
        catch (System.OperationCanceledException) { if (text.Length == 0) answer.Text = "Parei."; }
        catch (Exception ex)
        {
            Note("resposta", ex);
            answer.Text = _brain.ServerProcess == null ? "O motor fechou, talvez por falta de memória. Vou carregar de novo." : "Deu um erro ao responder. Tente outra vez.";
            if (_brain.ServerProcess == null) { _input.Enabled = _send.Enabled = false; _ = LoadAsync(); }
        }
        finally { _turn?.Dispose(); _turn = null; _send.Text = "Enviar"; }
    }

    private void Measure(double first, TimeSpan total, List<string> used)
    {
        var speed = _brain.Engine?.LastSpeed;
        var line = $"1ª palavra {first.ToString("0.0", Br)} s, tudo {Seconds(total)}"
            + (speed == null ? "" : $"; leu {speed.ReadTokens} a {speed.ReadPerSecond.ToString("0", Br)}/s, escreveu {speed.WrittenTokens} a {speed.WrittenPerSecond.ToString("0.0", Br)}/s")
            + $"; motor {ServerMemory()} MB, livre {FreeMemory()} MB";
        Status(line);
        _report.AppendLine(line + (used.Count > 0 ? $" [{string.Join(", ", used)}]" : "")); // nunca o que foi dito
    }

    /// <summary>Só páginas https, e quem abre é o navegador do celular.</summary>
    private void Open(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return;
        try { StartActivity(new Intent(Intent.ActionView, global::Android.Net.Uri.Parse(uri.AbsoluteUri))); }
        catch (ActivityNotFoundException) { }
    }

    // ── Medidas ───────────────────────────────────────────────

    private long FreeMemory()
    {
        var info = new ActivityManager.MemoryInfo();
        ((ActivityManager)GetSystemService(ActivityService)!).GetMemoryInfo(info);
        return info.AvailMem / 1_000_000;
    }

    private long ServerMemory()
    {
        try
        {
            var line = File.ReadLines($"/proc/{_brain.ServerProcess}/status").FirstOrDefault(l => l.StartsWith("VmRSS:"));
            return line == null ? 0 : long.Parse(new string(line.Where(char.IsDigit).ToArray())) / 1000;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException) { return 0; }
    }

    private void Note(string where, Exception ex) => _report.AppendLine($"erro ao {where}: {ex.GetType().Name}: {ex.Message}").AppendLine(_brain.ServerLog);

    private void CopyReport()
    {
        ((ClipboardManager)GetSystemService(ClipboardService)!).PrimaryClip = ClipData.NewPlainText("Medidas da Sexta-feira", _report.Length > 0 ? _report.ToString() : "Ainda sem medidas.");
        Toast.MakeText(this, "Medidas copiadas. As conversas não vão junto.", ToastLength.Long)!.Show();
    }

    private static string Gb(long bytes) => (bytes / 1e9).ToString("0.00", Br) + " GB";
    private static string Seconds(TimeSpan t) => t.TotalSeconds.ToString("0.0", Br) + " s";

    // ── Tela ──────────────────────────────────────────────────

    private void BuildScreen()
    {
        var root = new LinearLayout(this) { Orientation = Orientation.Vertical };
        root.SetBackgroundColor(Background);
        root.SetOnApplyWindowInsetsListener(new Insets(Dp(12)));

        var top = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        top.SetGravity(GravityFlags.CenterVertical);
        var title = Label("Sexta-feira", 22, Accent);
        top.AddView(title, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        top.AddView(Small("Nova conversa", () => { if (_turn != null) return; _brain.NewConversation(); _messages.RemoveAllViews(); }));
        top.AddView(Small("Copiar medidas", CopyReport));
        root.AddView(top);

        _status = Label("", 13, Dim);
        _status.SetPadding(0, Dp(4), 0, Dp(8));
        _status.AccessibilityLiveRegion = AccessibilityLiveRegion.Polite;
        root.AddView(_status);
        _progress = new ProgressBar(this, null, global::Android.Resource.Attribute.ProgressBarStyleHorizontal) { Max = 1000, Visibility = ViewStates.Gone };
        root.AddView(_progress, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));
        _main = new Button(this) { Visibility = ViewStates.Gone };
        _main.Click += (_, _) => _mainAction?.Invoke();
        root.AddView(_main);

        _messages = new LinearLayout(this) { Orientation = Orientation.Vertical };
        _scroll = new ScrollView(this) { FillViewport = true };
        _scroll.AddView(_messages);
        root.AddView(_scroll, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1));

        var bottom = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        _input = new EditText(this) { Hint = "Escreva para a Sexta-feira", Enabled = false, InputType = InputTypes.ClassText | InputTypes.TextFlagCapSentences };
        _input.SetTextColor(Text);
        _input.SetHintTextColor(Dim);
        _input.ImeOptions = ImeAction.Send;
        _input.EditorAction += (_, e) => { e.Handled = e.ActionId == ImeAction.Send; if (e.Handled && _turn == null && _send.Enabled) _ = SendAsync(); };
        bottom.AddView(_input, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        _send = new Button(this) { Text = "Enviar", Enabled = false };
        _send.Click += (_, _) => _ = SendAsync();
        bottom.AddView(_send);
        root.AddView(bottom);
        SetContentView(root);
    }

    private Action? _mainAction;
    private void MainButton(string text, Action action) { _main.Text = text; _mainAction = action; _main.Visibility = ViewStates.Visible; }
    private void Status(string text) => _status.Text = text;
    private int Dp(int value) => (int)(value * Resources!.DisplayMetrics!.Density);
    private void ScrollDown() => _scroll.Post(() => _scroll.FullScroll(FocusSearchDirection.Down));

    private TextView Label(string text, float size, Color color)
    {
        var view = new TextView(this) { Text = text, TextSize = size };
        view.SetTextColor(color);
        return view;
    }

    private Button Small(string text, Action action)
    {
        var button = new Button(this, null, global::Android.Resource.Attribute.BorderlessButtonStyle) { Text = text, TextSize = 12 };
        button.SetAllCaps(false);
        button.SetTextColor(Accent);
        button.Click += (_, _) => action();
        return button;
    }

    private TextView Bubble(string text, bool mine)
    {
        var view = Label(text, 16, Text);
        view.SetTextIsSelectable(true);
        view.SetPadding(Dp(14), Dp(10), Dp(14), Dp(10));
        var shape = new GradientDrawable();
        shape.SetColor(mine ? Mine : Hers);
        shape.SetCornerRadius(Dp(14));
        view.Background = shape;
        var layout = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent) { Gravity = mine ? GravityFlags.End : GravityFlags.Start };
        layout.SetMargins(mine ? Dp(40) : 0, Dp(6), mine ? 0 : Dp(40), Dp(6));
        _messages.AddView(view, layout);
        ScrollDown();
        return view;
    }

    /// <summary>A partir do Android 15 a tela vai até as bordas: sem isto, o teclado cobriria o campo de texto.</summary>
    private sealed class Insets(int margin) : Java.Lang.Object, View.IOnApplyWindowInsetsListener
    {
        public WindowInsets OnApplyWindowInsets(View v, WindowInsets insets)
        {
            var i = insets.GetInsets(WindowInsets.Type.SystemBars() | WindowInsets.Type.Ime() | WindowInsets.Type.DisplayCutout());
            v.SetPadding(i.Left + margin, i.Top + margin / 2, i.Right + margin, i.Bottom + margin / 2);
            return WindowInsets.Consumed!;
        }
    }
}
