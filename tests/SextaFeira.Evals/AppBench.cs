using System.Net;
using System.Net.WebSockets;
using System.Text;
using SextaFeira.Android;

namespace SextaFeira.Evals;

/// <summary>
/// O aplicativo Android sem o Android: a mesma tela, sessão e motor, num navegador do computador. Só a casca é de mentira.
/// Uso: --app 8090 --screen pasta-da-tela --engine pasta-do-motor --models pasta-do-modelo [--app-version 0.1.0]
/// </summary>
internal static class AppBench
{
    private const string Shell = """
        Object.defineProperty(navigator, 'userAgent', { value: navigator.userAgent + ' SextaFeiraApp/bancada' });
        addEventListener('load', () => {
          const pair = new MessageChannel(), ws = new WebSocket('ws://' + location.host + '/canal');
          ws.onopen = () => { pair.port1.onmessage = m => ws.send(m.data); ws.onmessage = m => pair.port1.postMessage(m.data); window.postMessage('sexta', '*', [pair.port2]); };
        });
        """;

    private sealed class Desk(string version) : IPhone
    {
        public string Version => version;
        public string Name => "Bancada";
        public string UpdateFolder { get; } = Path.Combine(Path.GetTempPath(), "sexta-atualizacao");
        public bool UnmeteredNetwork => true;
        public long FreeDisk => long.MaxValue;
        public long FreeMemoryMb => 0;
        public long MemoryOfMb(int? process) => 0;
        public void KeepAwake(bool on) { }
        public void Copy(string text) => Console.WriteLine($"── copiado ──\n{text}");
        public void Open(string url) => Console.WriteLine($"abriria {url}");
        public void Install(string package) => Console.WriteLine($"instalaria {package} ({new FileInfo(package).Length} bytes)");
    }

    public static async Task<int> RunAsync(int port, string screen, string engine, string models, string version)
    {
        WebSocket? socket = null;
        var sending = new SemaphoreSlim(1, 1);
        var data = Directory.CreateTempSubdirectory("sexta-app").FullName;
        using var session = new AppSession(new Brain(data, models, engine), new Desk(version), text => _ = Send(text));
        async Task Send(string text)
        {
            await sending.WaitAsync();
            try { if (socket is { State: WebSocketState.Open } s) await s.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, default); }
            finally { sending.Release(); }
        }
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://+:{port}/");
        listener.Start();
        session.Start();
        Console.WriteLine($"bancada em http://localhost:{port}");
        while (true)
        {
            var context = await listener.GetContextAsync();
            if (context.Request.IsWebSocketRequest)
            {
                socket = (await context.AcceptWebSocketAsync(null)).WebSocket;
                _ = Listen(socket);
                continue;
            }
            var path = context.Request.Url!.AbsolutePath.TrimStart('/') is { Length: > 0 } p ? p : "index.html";
            if (path == "casca.js") { await Reply(context, 200, "text/javascript", Encoding.UTF8.GetBytes(Shell)); continue; }
            var file = Path.GetFullPath(Path.Combine(screen, path));
            var found = file.StartsWith(Path.GetFullPath(screen), StringComparison.Ordinal) && File.Exists(file);
            var body = !found ? [] : path == "index.html" ? Encoding.UTF8.GetBytes((await File.ReadAllTextAsync(file)).Replace("<head>", "<head><script src='/casca.js'></script>")) : await File.ReadAllBytesAsync(file);
            await Reply(context, found ? 200 : 404, Path.GetExtension(path) switch { ".html" => "text/html", ".js" => "text/javascript", ".css" => "text/css", _ => "application/octet-stream" }, body);
        }

        static async Task Reply(HttpListenerContext context, int status, string type, byte[] body)
        {
            context.Response.StatusCode = status;
            context.Response.ContentType = type;
            context.Response.Headers["Content-Security-Policy"] = AppSession.PagePolicy; // a mesma proteção do aplicativo
            await context.Response.OutputStream.WriteAsync(body);
            context.Response.Close();
        }

        async Task Listen(WebSocket ws)
        {
            var buffer = new byte[64 * 1024];
            try
            {
                while (ws.State == WebSocketState.Open)
                {
                    var got = await ws.ReceiveAsync(buffer, default);
                    if (got.MessageType == WebSocketMessageType.Close) return;
                    _ = session.ReceiveAsync(Encoding.UTF8.GetString(buffer, 0, got.Count));
                }
            }
            catch (WebSocketException) { } // a página foi fechada ou recarregada
        }
    }
}
