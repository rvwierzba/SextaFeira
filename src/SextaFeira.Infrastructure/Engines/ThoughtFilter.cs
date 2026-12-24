namespace SextaFeira.Infrastructure.Engines;

/// <summary>
/// O Gemma do Google escreve o que pensou no começo da própria resposta, entre marcas, mesmo com o raciocínio desligado.
/// Sem isto, ela leria o pensamento em voz alta.
/// </summary>
internal sealed class ThoughtFilter
{
    private static readonly (string Open, string Close)[] Marks = [("<thought>", "</thought>"), ("<|channel>thought", "<channel|>")];
    private string _held = "";
    private string? _close;
    private bool _answering;

    public string Push(string text)
    {
        if (_answering) return text;
        _held += text;
        while (true)
        {
            if (_close != null)
            {
                var end = _held.IndexOf(_close, StringComparison.Ordinal);
                if (end < 0) return "";
                (_held, _close) = (_held[(end + _close.Length)..], null);
            }
            var start = _held.TrimStart();
            if (start.Length == 0) return "";
            if (Marks.FirstOrDefault(m => start.StartsWith(m.Open, StringComparison.Ordinal)) is { Open: { } open, Close: { } close }) { (_held, _close) = (start[open.Length..], close); continue; }
            if (Marks.Any(m => m.Open.StartsWith(start, StringComparison.Ordinal))) return ""; // ainda pode virar a marca
            (_held, _answering) = ("", true);
            return start;
        }
    }

    /// <summary>O que ficou preso quando a resposta acabou. Pensamento sem fim não é resposta.</summary>
    public string Flush() => _close != null || _answering ? "" : _held.Trim();
}
