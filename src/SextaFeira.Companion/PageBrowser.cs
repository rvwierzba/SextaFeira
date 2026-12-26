using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text.Json;
using SextaFeira.Application.Agent.Pages;
using SextaFeira.Domain.Agent;

namespace SextaFeira.Companion;

/// <summary>
/// A janela de navegador da web: o Edge ou o Chrome do computador, sem janela própria, com um perfil só dela. A imagem vai para a
/// tela dela, e o mouse e o teclado voltam. A maioria dos sites não aceita ser posta dentro de outra página; assim, eles abrem de verdade.
/// </summary>
public sealed class PageBrowser(string program, string profile) : IPageShell, IAsyncDisposable
{
    private readonly SemaphoreSlim _starting = new(1, 1), _sending = new(1, 1);
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _waiting = new();
    private const double Sharpness = 1.5; // telas do Windows costumam ampliar 125% ou 150%: com 1, a letra fica borrada
    private Process? _process;
    private ClientWebSocket? _socket;
    private int _next;
    private string _frameId = "";
    private (int Width, int Height) _size = (760, 560);
    private long _lastFrame;
    private readonly SemaphoreSlim _drawing = new(1, 1);
    private static readonly TimeSpan Pace = TimeSpan.FromMilliseconds(80);

    public PageView View { get; private set; } = new(false);
    public event Action<PageView>? Changed;
    /// <summary>Recebe cada imagem (JPEG em base64). A próxima só vem depois que esta foi entregue.</summary>
    public Func<string, Task>? Frame { get; set; }

    public static string? Find()
    {
        if (OperatingSystem.IsWindows())
        {
            string[] roots = [Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)];
            return roots.SelectMany(r => new[] { Path.Combine(r, "Microsoft", "Edge", "Application", "msedge.exe"), Path.Combine(r, "Google", "Chrome", "Application", "chrome.exe") }).FirstOrDefault(File.Exists);
        }
        if (OperatingSystem.IsMacOS()) return new[] { "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome", "/Applications/Microsoft Edge.app/Contents/MacOS/Microsoft Edge", "/Applications/Chromium.app/Contents/MacOS/Chromium" }.FirstOrDefault(File.Exists);
        return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':').SelectMany(d => new[] { "google-chrome", "microsoft-edge", "chromium", "chromium-browser" }.Select(n => Path.Combine(d, n))).FirstOrDefault(File.Exists);
    }

    public async Task OpenAsync(string url, CancellationToken ct)
    {
        await StartAsync(ct);
        await Quietly(() => ShowAsync(PageRules.Login(url)));
        Tell(View with { Open = true, Url = url, Title = "", Loading = true });
        // Uma página lenta não segura a resposta dela.
        _ = SendAsync("Page.navigate", new { url }, CancellationToken.None).ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
    }

    /// <summary>Num mundo separado: a página não enxerga nem troca as funções que o código das ordens usa.</summary>
    public async Task<string?> EvalAsync(string script, CancellationToken ct)
    {
        if (_socket == null) return null;
        try
        {
            var world = await SendAsync("Page.createIsolatedWorld", new { frameId = _frameId, worldName = "sexta" }, ct);
            var got = await SendAsync("Runtime.evaluate", new { expression = script, contextId = world.GetProperty("executionContextId").GetInt32(), returnByValue = true, userGesture = true }, ct);
            return got.GetProperty("result").TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        }
        catch (InvalidOperationException) { return null; } // a página trocou no meio
    }

    public async Task<bool> BackAsync(CancellationToken ct)
    {
        var past = await SendAsync("Page.getNavigationHistory", new { }, ct);
        var before = past.GetProperty("entries").EnumerateArray().Take(past.GetProperty("currentIndex").GetInt32()).LastOrDefault();
        if (before.ValueKind != JsonValueKind.Object || before.GetProperty("url").GetString() == "about:blank") return false; // a folha em branco do começo
        await SendAsync("Page.navigateToHistoryEntry", new { entryId = before.GetProperty("id").GetInt32() }, ct);
        return true;
    }

    public void Resize(bool wide) => Tell(View with { Wide = wide });

    public void Place(double x, double y, double width, double height)
    {
        if (width < 200 || height < 150 || _socket == null) return; // escondida: fica do tamanho que estava
        var size = ((int)Math.Min(width, 1920), (int)Math.Min(height, 1200));
        if (size == _size) return;
        _size = size;
        _ = Quietly(FitAsync);
    }

    public Task InputAsync(PageInput input) => _socket == null ? Task.CompletedTask : Quietly(async () =>
    {
        switch (input.Kind)
        {
            case "toque":
                await MouseAsync("mouseMoved", "none", 0);
                await MouseAsync("mousePressed", "left", 1);
                await MouseAsync("mouseReleased", "left", 1);
                break;
            case "roda": await SendAsync("Input.dispatchMouseEvent", new { type = "mouseWheel", x = input.X, y = input.Y, deltaX = 0, deltaY = Math.Clamp(input.Delta, -3000, 3000) }, default); break;
            case "texto": await SendAsync("Input.insertText", new { text = input.Text }, default); break;
            case "tecla" when Keys.TryGetValue(input.Text, out var code):
                var text = input.Text == "Enter" ? "\r" : null;
                await SendAsync("Input.dispatchKeyEvent", new { type = text == null ? "rawKeyDown" : "keyDown", key = input.Text, code = input.Text, windowsVirtualKeyCode = code, text }, default);
                await SendAsync("Input.dispatchKeyEvent", new { type = "keyUp", key = input.Text, code = input.Text, windowsVirtualKeyCode = code }, default);
                break;
        }
        Task MouseAsync(string type, string button, int clicks) => SendAsync("Input.dispatchMouseEvent", new { type, x = input.X, y = input.Y, button, clickCount = clicks }, default);
    });

    private static readonly Dictionary<string, int> Keys = new() { ["Enter"] = 13, ["Backspace"] = 8, ["Tab"] = 9, ["Escape"] = 27, ["Delete"] = 46, ["ArrowLeft"] = 37, ["ArrowUp"] = 38, ["ArrowRight"] = 39, ["ArrowDown"] = 40, ["PageUp"] = 33, ["PageDown"] = 34, ["Home"] = 36, ["End"] = 35 };

    public void Close()
    {
        var (process, socket) = (Interlocked.Exchange(ref _process, null), Interlocked.Exchange(ref _socket, null));
        try { if (process is { HasExited: false }) process.Kill(entireProcessTree: true); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        _shown = false;
        process?.Dispose();
        socket?.Dispose();
        foreach (var (id, waiting) in _waiting) if (_waiting.TryRemove(id, out _)) waiting.TrySetException(new InvalidOperationException("O navegador fechou."));
        Tell(new(false));
    }

    public ValueTask DisposeAsync() { Close(); return ValueTask.CompletedTask; }

    // ── Ligação com o navegador ──────────────────────────────────────────────

    private async Task StartAsync(CancellationToken ct)
    {
        await _starting.WaitAsync(ct);
        try
        {
            if (_socket is { State: WebSocketState.Open }) return;
            Close();
            Directory.CreateDirectory(profile);
            var portFile = Path.Combine(profile, "DevToolsActivePort");
            await StopForgottenAsync(portFile);
            File.Delete(portFile);
            var psi = new ProcessStartInfo(program) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
            // Porta sorteada, só neste computador; o navegador recusa pedidos vindos de páginas.
            foreach (var a in new[] { "--window-position=-32000,-32000", "--disable-backgrounding-occluded-windows", "--disable-renderer-backgrounding", "--disable-features=CalculateNativeWinOcclusion", "--remote-debugging-port=0", "--remote-debugging-address=127.0.0.1", $"--user-data-dir={profile}", "--no-first-run", "--no-default-browser-check", "--disable-extensions", "--disable-sync", $"--window-size={_size.Width},{_size.Height}", "--lang=pt-BR", "--app=about:blank" }) psi.ArgumentList.Add(a);
            var process = _process = Process.Start(psi) ?? throw new IOException("O navegador não abriu.");
            process.BeginErrorReadLine();
            process.BeginOutputReadLine();
            var port = 0;
            for (var tries = 0; port == 0; tries++)
            {
                if (tries > 100) { Close(); throw new TimeoutException("O navegador demorou para abrir."); }
                await Task.Delay(100, ct);
                port = PortIn(portFile);
            }
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            var targets = await http.GetFromJsonAsync<JsonElement>($"http://127.0.0.1:{port}/json/list", ct);
            var page = targets.EnumerateArray().First(t => t.GetProperty("type").GetString() == "page");
            var socket = new ClientWebSocket();
            await socket.ConnectAsync(new Uri(page.GetProperty("webSocketDebuggerUrl").GetString()!), ct);
            _socket = socket;
            _ = Task.Run(() => ListenAsync(socket), CancellationToken.None);
            await SendAsync("Page.enable", new { }, ct);
            _frameId = (await SendAsync("Page.getFrameTree", new { }, ct)).GetProperty("frameTree").GetProperty("frame").GetProperty("id").GetString()!;
            await SendAsync("Page.addScriptToEvaluateOnNewDocument", new { source = PageScript.SameWindow }, ct);
            await Quietly(() => SendAsync("Browser.setDownloadBehavior", new { behavior = "deny" }, ct)); // nada é baixado sem a pessoa ver onde
            HideButton(process);
            await FitAsync();
        }
        finally { _starting.Release(); }
    }

    /// <summary>A janela de verdade fica fora da tela; aqui ela sai também da barra de tarefas.</summary>
    private static void HideButton(Process process)
    {
        if (!OperatingSystem.IsWindows()) return;
        process.Refresh();
        if (process.MainWindowHandle is not (not 0 and var window)) return;
        const int exStyle = -20, toolWindow = 0x80, appWindow = 0x40000;
        SetWindowLongPtr(window, exStyle, GetWindowLongPtr(window, exStyle) & ~appWindow | toolWindow);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint window, int index);
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern nint SetWindowLongPtr(nint window, int index, nint value);

    /// <summary>O ajudante caiu e deixou um navegador aberto neste perfil: sem fechar aquele, o novo não abre.</summary>
    private static async Task StopForgottenAsync(string portFile)
    {
        if (PortIn(portFile) is not (> 0 and var port)) return;
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            using var socket = new ClientWebSocket();
            await socket.ConnectAsync(new Uri($"ws://127.0.0.1:{port}{File.ReadLines(portFile).ElementAt(1)}"), limit.Token);
            await socket.SendAsync("""{"id":1,"method":"Browser.close"}"""u8.ToArray(), WebSocketMessageType.Text, true, limit.Token);
            await socket.ReceiveAsync(new byte[4096], limit.Token);
            await Task.Delay(1000, limit.Token);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or IOException or ArgumentException or UriFormatException) { }
    }

    private static int PortIn(string file)
    {
        try { return File.Exists(file) && File.ReadLines(file).FirstOrDefault() is { } line && int.TryParse(line, out var port) ? port : 0; }
        catch (IOException) { return 0; } // ainda está sendo escrito
    }

    private async Task FitAsync()
    {
        if (_shown) return;
        var (width, height) = _size;
        await SendAsync("Emulation.setDeviceMetricsOverride", new { width, height, deviceScaleFactor = Sharpness, mobile = false }, default);
        await SendAsync("Page.startScreencast", new { format = "jpeg", quality = 72, maxWidth = (int)(width * Sharpness), maxHeight = (int)(height * Sharpness), everyNthFrame = 1 }, default);
    }

    private async Task<JsonElement> SendAsync(string method, object args, CancellationToken ct)
    {
        var socket = _socket ?? throw new InvalidOperationException("O navegador está fechado.");
        var id = Interlocked.Increment(ref _next);
        var answer = _waiting[id] = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var body = JsonSerializer.SerializeToUtf8Bytes(new { id, method, @params = args });
            await _sending.WaitAsync(ct);
            try { await socket.SendAsync(body, WebSocketMessageType.Text, true, ct); }
            catch (ObjectDisposedException) { throw new InvalidOperationException("O navegador fechou."); }
            finally { _sending.Release(); }
            return await answer.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
        }
        finally { _waiting.TryRemove(id, out _); }
    }

    private async Task ListenAsync(ClientWebSocket socket)
    {
        var buffer = new byte[256 * 1024];
        using var message = new MemoryStream();
        try
        {
            while (socket.State == WebSocketState.Open)
            {
                var got = await socket.ReceiveAsync(buffer, default);
                if (got.MessageType == WebSocketMessageType.Close) break;
                message.Write(buffer, 0, got.Count);
                if (!got.EndOfMessage) continue;
                using var doc = JsonDocument.Parse(message.GetBuffer().AsMemory(0, (int)message.Length));
                Received(doc.RootElement);
                message.SetLength(0);
            }
        }
        catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException or OperationCanceledException or IOException) { }
        if (_socket == socket) Close(); // o navegador fechou sozinho
    }

    private void Received(JsonElement m)
    {
        if (m.TryGetProperty("id", out var id))
        {
            if (!_waiting.TryRemove(id.GetInt32(), out var waiting)) return;
            if (m.TryGetProperty("error", out var error)) waiting.TrySetException(new InvalidOperationException(error.GetProperty("message").GetString()));
            else waiting.TrySetResult(m.GetProperty("result").Clone());
            return;
        }
        var p = m.GetProperty("params");
        switch (m.GetProperty("method").GetString())
        {
            case "Page.screencastFrame": _ = Quietly(() => FrameAsync(p.GetProperty("data").GetString()!, p.GetProperty("sessionId").GetInt32())); break;
            case "Page.frameNavigated" when !p.GetProperty("frame").TryGetProperty("parentId", out _):
                _frameId = p.GetProperty("frame").GetProperty("id").GetString()!;
                At(p.GetProperty("frame").GetProperty("url").GetString()!);
                break;
            case "Page.navigatedWithinDocument" when p.GetProperty("frameId").GetString() == _frameId: At(p.GetProperty("url").GetString()!); break;
            case "Page.frameStartedLoading" when p.GetProperty("frameId").GetString() == _frameId: if (View.Open) Tell(View with { Loading = true }); break;
            case "Page.frameStoppedLoading" when p.GetProperty("frameId").GetString() == _frameId: if (View.Open) Tell(View with { Loading = false }); _ = Quietly(TitleAsync); break;
            case "Page.domContentEventFired": _ = Quietly(TitleAsync); break;
            // Um aviso da página travaria tudo: recusa. O de sair da página, deixa sair.
            case "Page.javascriptDialogOpening": var leave = p.GetProperty("type").GetString() == "beforeunload"; _ = Quietly(() => SendAsync("Page.handleJavaScriptDialog", new { accept = leave }, default)); break;
        }
    }

    private void At(string url)
    {
        if (!View.Open || url == "about:blank") return;
        if (PageRules.Instead(url) is { } other) { _ = Quietly(() => SendAsync("Page.navigate", new { url = other }, default)); return; }
        Tell(View with { Url = url, Title = url == View.Url ? View.Title : "" });
        _ = Quietly(TitleAsync);
        // Entrar com o Google, o Facebook ou a Apple passa pelo site deles: a janela fica até voltar para o player.
        _ = Quietly(() => ShowAsync(PageRules.Login(url) || _shown && !PageRules.Player(url)));
    }

    private bool _shown;

    /// <summary>Na hora da senha, a janela de verdade aparece: a pessoa digita direto no navegador, sem passar por aqui. Entrou, some de novo.</summary>
    private async Task ShowAsync(bool show)
    {
        if (show == _shown) return;
        _shown = show;
        var window = (await SendAsync("Browser.getWindowForTarget", new { }, default)).GetProperty("windowId").GetInt32();
        var at = show ? 80 : -32000;
        if (show) await SendAsync("Emulation.clearDeviceMetricsOverride", new { }, default);
        await SendAsync("Browser.setWindowBounds", new { windowId = window, bounds = new { left = at, top = at, width = show ? 560 : _size.Width, height = show ? 760 : _size.Height } }, default);
        if (show) await SendAsync("Page.bringToFront", new { }, default); else await FitAsync();
    }

    private async Task TitleAsync()
    {
        var got = await SendAsync("Runtime.evaluate", new { expression = "document.title", returnByValue = true }, default);
        if (View.Open && got.GetProperty("result").TryGetProperty("value", out var title) && title.GetString() is { } text) Tell(View with { Title = text.Length > 200 ? text[..200] : text });
    }

    private async Task FrameAsync(string jpeg, int session)
    {
        await _drawing.WaitAsync();
        try
        {
            // Até umas doze imagens por segundo: mais que isso só gasta processador.
            var spent = Stopwatch.GetElapsedTime(_lastFrame);
            if (_lastFrame != 0 && spent < Pace) await Task.Delay(Pace - spent);
            _lastFrame = Stopwatch.GetTimestamp();
            if (Frame != null && View.Open) await Frame(jpeg);
        }
        finally
        {
            _drawing.Release();
            await SendAsync("Page.screencastFrameAck", new { sessionId = session }, default);
        }
    }

    private void Tell(PageView view) { if (view == View) return; View = view; Changed?.Invoke(view); }

    /// <summary>O que acontece entre uma página e outra pode falhar sem importar: a próxima imagem corrige.</summary>
    private static async Task Quietly(Func<Task> work)
    {
        try { await work(); }
        catch (Exception ex) when (ex is InvalidOperationException or WebSocketException or IOException or TimeoutException or OperationCanceledException or Microsoft.AspNetCore.SignalR.HubException) { }
    }
}
