using System.Diagnostics;
using System.Text;

namespace SextaFeira.Companion;

public sealed record ShellResult(int Code, string Output, string Error)
{
    public bool Ok => Code == 0;
    public string All => $"{Output}\n{Error}".Trim();
}

/// <summary>Roda programas sem passar por um interpretador de comandos: nada do que a pessoa disse vira comando.</summary>
public static class Shell
{
    public static async Task<ShellResult> RunAsync(string file, IEnumerable<string> args, string cwd, CancellationToken ct,
        TimeSpan? timeout = null, string? input = null, Action<string>? onLine = null, IReadOnlyDictionary<string, string?>? env = null)
    {
        var psi = new ProcessStartInfo(file)
        {
            WorkingDirectory = cwd, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        foreach (var (name, value) in env ?? new Dictionary<string, string?>())
            if (value == null) psi.Environment.Remove(name); else psi.Environment[name] = value;

        using var process = Process.Start(psi) ?? throw new InvalidOperationException($"Não consegui iniciar {Path.GetFileName(file)}.");
        // A conversa tem preferência: programar e testar ocupam o processador só no que sobra. Os filhos herdam.
        try { process.PriorityClass = ProcessPriorityClass.BelowNormal; }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { /* já terminou */ }
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout ?? TimeSpan.FromMinutes(1));
        try
        {
            var error = process.StandardError.ReadToEndAsync(limit.Token);
            var output = ReadAsync(process.StandardOutput, onLine, limit.Token);
            if (input != null) await process.StandardInput.WriteAsync(input.AsMemory(), limit.Token);
            process.StandardInput.Close();
            await process.WaitForExitAsync(limit.Token);
            return new(process.ExitCode, await output, await error);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            if (ct.IsCancellationRequested) throw;
            return new(-1, "", "demorou demais e foi interrompido");
        }
    }

    private static async Task<string> ReadAsync(StreamReader reader, Action<string>? onLine, CancellationToken ct)
    {
        if (onLine == null) return await reader.ReadToEndAsync(ct);
        while (await reader.ReadLineAsync(ct) is { } line) onLine(line);
        return "";
    }

    /// <summary>Procura um programa no PATH, com a extensão que o sistema usa.</summary>
    public static string? Find(string name)
    {
        string[] names = OperatingSystem.IsWindows() ? [name + ".exe", name + ".cmd"] : [name];
        return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .SelectMany(dir => names.Select(n => Path.Combine(dir.Trim('"'), n))).FirstOrDefault(File.Exists);
    }
}
