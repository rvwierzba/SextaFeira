using SextaFeira.Domain.Agent;

namespace SextaFeira.Companion;

/// <summary>Põe a versão nova no ar pelo Docker. Se ela não responder, volta para a anterior.</summary>
public sealed class Updater
{
    private const string Service = "sextafeira", Image = "sextafeira:latest", Previous = "sextafeira:anterior";

    private readonly Func<string[], CancellationToken, Task<ShellResult>> _docker;
    private readonly Func<CancellationToken, Task<bool>> _responds;

    public Updater(string root, Uri server) : this(
        (args, ct) => Shell.Find("docker") is { } docker ? Shell.RunAsync(docker, args, root, ct, TimeSpan.FromMinutes(20)) : Task.FromResult(new ShellResult(-1, "", "sem Docker")),
        ct => RespondsAsync(server, ct)) { }

    internal Updater(Func<string[], CancellationToken, Task<ShellResult>> docker, Func<CancellationToken, Task<bool>> responds) => (_docker, _responds) = (docker, responds);

    public async Task<bool> UsesDockerAsync(CancellationToken ct) =>
        (await DockerAsync(ct, "compose", "ps", "-q", Service)) is { Ok: true, Output.Length: > 0 };

    public async Task<CompanionReply> ApplyAsync(CancellationToken ct)
    {
        await DockerAsync(ct, "image", "tag", Image, Previous);
        if (!(await DockerAsync(ct, "compose", "build", Service)).Ok) return new(false, "A versão nova não montou, então continuo na anterior.");
        if ((await DockerAsync(ct, "compose", "up", "-d", Service)).Ok && await _responds(ct)) return new(true, "Pronto, já estou na versão nova.");
        await DockerAsync(ct, "image", "tag", Previous, Image);
        await DockerAsync(ct, "compose", "up", "-d", "--force-recreate", Service);
        await _responds(ct);
        return new(false, "A versão nova não abriu direito, então voltei para a anterior.");
    }

    private static async Task<bool> RespondsAsync(Uri server, CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
        for (var i = 0; i < 60; i++, await Task.Delay(2000, ct))
            try { if ((await http.GetAsync(new Uri(server, "/api/status"), ct)).IsSuccessStatusCode) return true; }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested) { }
        return false;
    }

    private Task<ShellResult> DockerAsync(CancellationToken ct, params string[] args) => _docker(args, ct);
}
