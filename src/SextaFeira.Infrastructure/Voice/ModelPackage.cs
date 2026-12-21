using Microsoft.Extensions.Logging;
using SextaFeira.Infrastructure.Storage;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace SextaFeira.Infrastructure.Voice;

/// <summary>Modelos de voz publicados pelo projeto sherpa-onnx. São baixados uma vez e ficam em data/models.</summary>
internal static class ModelPackage
{
    private const string Releases = "https://github.com/k2-fsa/sherpa-onnx/releases/download/";

    /// <summary>O tar do sistema é várias vezes mais rápido; sem ele (ou sem bzip2), extrai em C#.</summary>
    private static async Task<bool> TryNativeTarAsync(string archive, string target, CancellationToken ct)
    {
        try
        {
            using var tar = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("tar", ["-xjf", archive, "-C", target])
                { CreateNoWindow = true, UseShellExecute = false });
            if (tar == null) return false;
            await tar.WaitForExitAsync(ct);
            return tar.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    /// <param name="package">Caminho do pacote nas releases, sem ".tar.bz2" (ex.: "tts-models/kokoro-multi-lang-v1_0").</param>
    /// <returns>Pasta com o modelo extraído.</returns>
    public static async Task<string> EnsureAsync(string package, string label, Action<string> status, ILogger logger, CancellationToken ct)
    {
        var name = package[(package.LastIndexOf('/') + 1)..];
        var target = Path.Combine(DataPaths.Models, name);
        if (Directory.Exists(target)) return target;

        var archive = target + ".tar.bz2.part";
        var temp = target + ".extraindo";
        if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        logger.LogInformation("Baixando {Label} ({Name})", label, name);
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(60) };
            using var response = await http.GetAsync($"{Releases}{package}.tar.bz2", HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength ?? 0;
            await using (var source = await response.Content.ReadAsStreamAsync(ct))
            await using (var file = File.Create(archive))
            {
                var buffer = new byte[1 << 17];
                long done = 0;
                int read, last = -1;
                while ((read = await source.ReadAsync(buffer, ct)) > 0)
                {
                    await file.WriteAsync(buffer.AsMemory(0, read), ct);
                    done += read;
                    var percent = total > 0 ? (int)(done * 100 / total) : 0;
                    if (percent != last) status($"baixando {label}: {last = percent}% de {total / 1_000_000} MB (só na primeira vez)");
                }
                if (total > 0 && done != total) throw new IOException($"Download de {label} incompleto.");
            }

            status($"extraindo {label}...");
            Directory.CreateDirectory(temp);
            if (!await TryNativeTarAsync(archive, temp, ct))
            using (var stream = File.OpenRead(archive))
            using (var reader = ReaderFactory.OpenReader(stream))
                while (reader.MoveToNextEntry())
                {
                    ct.ThrowIfCancellationRequested();
                    if (!reader.Entry.IsDirectory)
                        reader.WriteEntryToDirectory(temp, new ExtractionOptions { ExtractFullPath = true, Overwrite = true });
                }
            // Só vira definitivo depois de completo: uma queda no meio não deixa um modelo pela metade.
            Directory.Move(Path.Combine(temp, name), target);
            return target;
        }
        finally
        {
            if (File.Exists(archive)) File.Delete(archive);
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        }
    }
}
