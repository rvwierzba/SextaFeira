using System.Net;
using System.Net.WebSockets;
using System.Text;
using SextaFeira.Android;

namespace SextaFeira.Evals;

/// <summary>
/// O aplicativo Android sem o Android: a mesma tela, sessão e motor, num navegador do computador. Só a casca é de mentira.
/// Uso: --app 8090 --screen pasta-da-tela --engine pasta-do-motor --models pasta-do-modelo [--app-version 0.1.0]
/// [--speech pasta com a voz e o ouvido já baixados] [--data pasta para os dados continuarem na próxima vez] [--clips pasta com 0.wav, 1.wav...]: no console da página, dizer(0) toca a gravação no microfone.
/// </summary>
internal static class AppBench
{
    private const string Shell = """
        Object.defineProperty(navigator, 'userAgent', { value: navigator.userAgent + ' SextaFeiraApp/bancada' });
        addEventListener('load', () => {
          const pair = new MessageChannel(), ws = new WebSocket('ws://' + location.host + '/canal');
          ws.onopen = () => { pair.port1.onmessage = m => ws.send(m.data); ws.onmessage = m => pair.port1.postMessage(m.data); window.postMessage('sexta', '*', [pair.port2]); };
        });
        const som = new AudioContext(), microfone = som.createMediaStreamDestination(); // microfone de verdade não para no silêncio
        const quieto = som.createConstantSource(); quieto.offset.value = 1e-5; quieto.connect(microfone); quieto.start();
        window.dizer = async n => {
          await som.resume();
          const s = som.createBufferSource();
          s.buffer = await som.decodeAudioData(await (await fetch(`/clips/${n}.wav`)).arrayBuffer());
          s.connect(microfone); s.start();
          return s.buffer.duration;
        };
        navigator.mediaDevices.getUserMedia = async () => microfone.stream.clone();
        """;

    private sealed class Desk(string version) : IPhone
    {
        public string Version => version;
        public string Name => "Bancada";
        public string UpdateFolder { get; } = Path.Combine(Path.GetTempPath(), "sexta-atualizacao");
        public bool UnmeteredNetwork => true;
        public long FreeDisk => long.MaxValue;
        public long FreeMemoryMb => 0;
        public long MemoryOfMb(int? process) => File.Exists($"/proc/{process}/status") ? long.Parse(new string([.. File.ReadLines($"/proc/{process}/status").First(l => l.StartsWith("VmRSS:")).Where(char.IsDigit)])) / 1000 : 0;
        public void KeepAwake(bool on) { }
        public void Copy(string text) => Console.WriteLine($"── copiado ──\n{text}");
        public void StayAlive(bool on) { }
        public bool OpenApp(string name) => false;
        public void MediaKey(string action) => Console.WriteLine($"tecla {action}");
        private int _volume = 50;
        public int Volume(int? set = null) => _volume = set ?? _volume;
        public bool PlayInSpotify(string query) => false;
        public void Open(string url) => Console.WriteLine($"abriria {url}");
        public IReadOnlyList<PhoneExit> Exits => [];
        public IReadOnlyList<SextaFeira.Infrastructure.Voice.ISystemEar> SystemEars => [];
        public SextaFeira.Infrastructure.Voice.ISystemVoice? SystemVoice => null;
        public void Install(string package) => Console.WriteLine($"instalaria {package} ({new FileInfo(package).Length} bytes)");
    }

    public static async Task<int> RunAsync(int port, string screen, string engine, string models, string version, string? speech, string? clips, string? keep)
    {
        WebSocket? socket = null;
        var sending = new SemaphoreSlim(1, 1);
        var data = keep != null ? Directory.CreateDirectory(keep).FullName : Directory.CreateTempSubdirectory("sexta-app").FullName;
        if (speech != null && !Directory.Exists(Path.Combine(data, "models"))) Directory.CreateSymbolicLink(Path.Combine(data, "models"), Path.GetFullPath(speech));
        var desk = new Desk(version);
        using var session = new AppSession(new Brain(data, models, engine, desk), desk, text => _ = Send(text));
        async Task Send(string text)
        {
            await sending.WaitAsync();
            try { if (socket is { State: WebSocketState.Open } s) await s.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, default); }
            finally { sending.Release(); }
        }
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://+:{port}/");
        listener.Start();
        _ = Task.Run(session.StartAsync);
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
            if (clips != null && path.StartsWith("clips/") && int.TryParse(Path.GetFileNameWithoutExtension(path), out var clip)) { await Reply(context, 200, "audio/wav", await File.ReadAllBytesAsync(Path.Combine(clips, $"{clip}.wav"))); continue; }
            var file = Path.GetFullPath(Path.Combine(screen, path));
            var found = file.StartsWith(Path.GetFullPath(screen), StringComparison.Ordinal) && File.Exists(file);
            var body = !found ? [] : path == "index.html" ? Encoding.UTF8.GetBytes((await File.ReadAllTextAsync(file)).Replace("<head>", "<head><script src='/casca.js'></script>")) : await File.ReadAllBytesAsync(file);
            await Reply(context, found ? 200 : 404, Path.GetExtension(path) switch { ".html" => "text/html", ".js" => "text/javascript", ".css" => "text/css", ".mjs" => "text/javascript", ".wasm" => "application/wasm", _ => "application/octet-stream" }, body);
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
            using var message = new MemoryStream(); // uma fala inteira não cabe num pedaço só
            try
            {
                while (ws.State == WebSocketState.Open)
                {
                    var got = await ws.ReceiveAsync(buffer, default);
                    if (got.MessageType == WebSocketMessageType.Close) return;
                    message.Write(buffer, 0, got.Count);
                    if (!got.EndOfMessage) continue;
                    _ = session.ReceiveAsync(Encoding.UTF8.GetString(message.ToArray()));
                    message.SetLength(0);
                }
            }
            catch (WebSocketException) { } // a página foi fechada ou recarregada
        }
    }
}
