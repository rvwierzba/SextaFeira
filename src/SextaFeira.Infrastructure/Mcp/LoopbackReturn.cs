using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Web;

namespace SextaFeira.Infrastructure.Mcp;

/// <summary>
/// No celular não há servidor: enquanto um login está aberto, isto escuta só o próprio aparelho, no mesmo endereço de volta da
/// web, e fecha assim que ele termina.
/// </summary>
public sealed class LoopbackReturn : IDisposable
{
    private readonly LoginCallbacks _logins;
    private readonly int _port;
    private readonly object _lock = new();
    private TcpListener? _listener;

    /// <summary>Um login abriu (endereço) ou todos terminaram (nulo).</summary>
    public event Action<Uri?>? Login;

    public LoopbackReturn(LoginCallbacks logins, int port)
    {
        (_logins, _port) = (logins, port);
        logins.Opened += Open;
        logins.Closed += Close;
    }

    private void Open(Uri login)
    {
        lock (_lock)
            if (_listener == null)
            {
                _listener = new TcpListener(IPAddress.Loopback, _port);
                _listener.Start();
                _ = ServeAsync(_listener);
            }
        Login?.Invoke(login);
    }

    private void Close()
    {
        lock (_lock) { _listener?.Stop(); _listener = null; }
        Login?.Invoke(null);
    }

    private async Task ServeAsync(TcpListener listener)
    {
        while (true)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(); }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException or InvalidOperationException) { return; }
            _ = AnswerAsync(client);
        }
    }

    private async Task AnswerAsync(TcpClient client)
    {
        try
        {
            using (client)
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
            {
                var stream = client.GetStream();
                var buffer = new byte[8192];
                var length = 0;
                while (length < buffer.Length && !Encoding.ASCII.GetString(buffer, 0, length).Contains("\r\n\r\n"))
                    if (await stream.ReadAsync(buffer.AsMemory(length), timeout.Token) is > 0 and var read) length += read; else break;
                var target = Encoding.ASCII.GetString(buffer, 0, length).Split(' ') is ["GET", var t, ..] ? t : "";
                var known = target.StartsWith("/oauth/callback?", StringComparison.Ordinal);
                var q = HttpUtility.ParseQueryString(known ? target["/oauth/callback?".Length..] : "");
                var page = Encoding.UTF8.GetBytes(known ? _logins.Answer(q["state"], q["code"], q["iss"], q["error"]) : "");
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {(known ? "200 OK" : "404 Not Found")}\r\nContent-Type: text/html; charset=utf-8\r\nCache-Control: no-store\r\nContent-Length: {page.Length}\r\nConnection: close\r\n\r\n"), timeout.Token);
                await stream.WriteAsync(page, timeout.Token);
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException) { } // o navegador desistiu
    }

    public void Dispose() { _logins.Opened -= Open; _logins.Closed -= Close; lock (_lock) { _listener?.Stop(); _listener = null; } }
}
