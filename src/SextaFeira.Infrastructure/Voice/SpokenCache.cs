namespace SextaFeira.Infrastructure.Voice;

/// <summary>
/// Frases curtas já faladas ("Vou pesquisar.", "Sim?"), prontas para tocar de novo sem gerar outra vez.
/// É o mesmo áudio, da mesma voz. Só na memória: nada do que ela fala vai para o disco. No limite, sai a usada há mais tempo.
/// </summary>
public sealed class SpokenCache(int max = 64)
{
    private const int MaxLetters = 48;
    private readonly Dictionary<string, (byte[][] Pieces, long Used)> _items = [];
    private readonly object _lock = new();
    private long _clock;

    public byte[][]? Get(string text)
    {
        lock (_lock)
        {
            if (!_items.TryGetValue(text, out var found)) return null;
            _items[text] = (found.Pieces, ++_clock);
            return found.Pieces;
        }
    }

    /// <summary>Guarde só fala gerada até o fim: uma interrompida tocaria cortada para sempre.</summary>
    public void Keep(string text, IEnumerable<byte[]> pieces)
    {
        if (text.Length > MaxLetters) return;
        lock (_lock)
        {
            _items[text] = ([.. pieces], ++_clock);
            if (_items.Count > max) _items.Remove(_items.MinBy(i => i.Value.Used).Key);
        }
    }
}
