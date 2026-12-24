using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace SextaFeira.Infrastructure.Engines;

/// <summary>Quais núcleos usar: num celular, os lentos seguram os rápidos, porque todos esperam o último terminar.</summary>
public sealed record FastCores(int Threads, string Mask)
{
    public static FastCores Pick(IReadOnlyList<long> maxFrequencies)
    {
        if (maxFrequencies.Count == 0 || maxFrequencies.Max() <= 0) return new(Math.Clamp(Environment.ProcessorCount / 2, 1, 4), "");
        var ranked = maxFrequencies.Select((f, i) => (f, i)).OrderByDescending(c => c.f).ToList();
        var fast = ranked.Where(c => c.f >= ranked[0].f * 0.8).ToList();
        if (fast.Count < 3) fast = ranked.Take(4).ToList(); // um núcleo "prime" sozinho não dá conta
        fast = fast.Take(6).ToList();
        return new(fast.Count, fast.Aggregate(0UL, (mask, c) => mask | 1UL << c.i).ToString("X"));
    }

    public static FastCores Detect()
    {
        var found = new List<long>();
        for (var i = 0; i < Math.Min(Environment.ProcessorCount, 64); i++)
        {
            try { found.Add(long.Parse(File.ReadAllText($"/sys/devices/system/cpu/cpu{i}/cpufreq/cpuinfo_max_freq"))); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException) { return Pick([]); }
        }
        return Pick(found);
    }
}

/// <summary>Conversa ou vetores: o llama-server faz uma coisa ou outra.</summary>
public enum ServerRole { Chat, Vectors }

/// <summary>
/// Liga o llama-server como processo filho, só neste aparelho. No Android qualquer aplicativo alcança o 127.0.0.1,
/// então cada partida sorteia a porta e uma chave.
/// </summary>
public sealed class LlamaServerProcess(string executable, string modelPath, FastCores cores, ServerRole role = ServerRole.Chat, string? readings = null) : IDisposable
{
    private const int KeptLines = 60;
    private readonly Queue<string> _log = new();
    private Process? _process;

    public string BaseUrl { get; private set; } = "";
    public string ApiKey { get; private set; } = "";
    public TimeSpan LoadTime { get; private set; }
    public int? ProcessId => _process is { HasExited: false } p ? p.Id : null;
    public string Log { get { lock (_log) return string.Join('\n', _log); } }

    internal static IReadOnlyList<string> Arguments(string modelPath, int port, FastCores cores, ServerRole role = ServerRole.Chat, string? readings = null)
    {
        List<string> args =
        [
            "-m", modelPath, "--host", "127.0.0.1", "--port", port.ToString(), "--no-ui", "--no-slots", "--cache-ram", "0", "-t", cores.Threads.ToString(),
            "--poll", "0", // esperar dormindo: girando à toa, com a tela disputando os núcleos, escrevia 4 vezes mais devagar
            .. role == ServerRole.Vectors ? (string[])["--embeddings", "-c", "512", "-np", "1", "-b", "512", "-ub", "512"] :
            [
                "--jinja", "-c", "8192", "-np", "2", // papo e tarefa, 4096 cada um
                "-b", "64", "-ub", "64",             // lote pequeno: menos memória, e na CPU a velocidade é a mesma
            ],
        ];
        if (readings != null) args.AddRange(["--slot-save-path", readings + Path.DirectorySeparatorChar]);
        if (cores.Mask.Length > 0) args.AddRange(["--cpu-mask", cores.Mask]);
        return args;
    }

    public async Task StartAsync(IHttpClientFactory http, CancellationToken ct = default)
    {
        Stop();
        if (readings != null) Directory.CreateDirectory(readings);
        var port = FreePort();
        BaseUrl = $"http://127.0.0.1:{port}";
        ApiKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        var folder = Path.GetDirectoryName(executable)!;
        var info = new ProcessStartInfo(executable, Arguments(modelPath, port, cores, role, readings))
        {
            WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
        };
        info.Environment["LD_LIBRARY_PATH"] = folder;
        // No Android não há pasta de usuário; sem isto o llama.cpp não sabe onde pôr arquivos temporários.
        info.Environment["HOME"] = info.Environment["TMPDIR"] = Path.GetDirectoryName(modelPath)!;
        (info.Environment["OMP_WAIT_POLICY"], info.Environment["GOMP_SPINCOUNT"], info.Environment["KMP_BLOCKTIME"]) = ("passive", "0", "0"); // o mesmo do --poll, para builds com OpenMP
        info.Environment["LLAMA_API_KEY"] = ApiKey; // por aqui ela não aparece na linha de comando

        var watch = Stopwatch.StartNew();
        var process = new Process { StartInfo = info };
        process.OutputDataReceived += (_, e) => Keep(e.Data);
        process.ErrorDataReceived += (_, e) => Keep(e.Data);
        process.Start();
        _process = process;
        // Ele usa todos os núcleos que recebeu. Com a mesma prioridade da tela, ela ficava sem vez, e o Android fechava o
        // aplicativo por não responder. As threads que ele cria depois herdam isto.
        if (!OperatingSystem.IsWindows() && setpriority(0, process.Id, 5) != 0) Keep("não consegui baixar a prioridade do motor");
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var client = http.CreateClient("probe");
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (process.HasExited) throw new InvalidOperationException($"O motor fechou ao carregar o modelo (código {process.ExitCode}).");
            try
            {
                using var response = await client.GetAsync($"{BaseUrl}/health", ct);
                if (response.IsSuccessStatusCode) break;
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested) { }
            await Task.Delay(200, ct);
        }
        LoadTime = watch.Elapsed;
    }

    [System.Runtime.InteropServices.DllImport("libc")] private static extern int setpriority(int which, int id, int priority);

    public void Stop()
    {
        if (_process is not { } p) return;
        _process = null;
        try { if (!p.HasExited) p.Kill(); } catch (InvalidOperationException) { }
        p.Dispose();
    }

    public void Dispose() => Stop();

    private void Keep(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        lock (_log) { _log.Enqueue(line); if (_log.Count > KeptLines) _log.Dequeue(); }
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
