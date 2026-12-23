namespace SextaFeira.Infrastructure.Voice;

/// <summary>Mostra o download em porcentagem, só quando ela muda.</summary>
internal sealed class Percent(string label, long total, Action<string> status) : IProgress<long>
{
    private int _last = -1;

    public void Report(long done)
    {
        var percent = (int)(done * 100 / total);
        if (percent != _last) status($"baixando {label}: {_last = percent}% de {total / 1_000_000} MB (só na primeira vez)");
    }
}
