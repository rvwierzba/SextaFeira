using System.Text.Json;
using System.Text.RegularExpressions;

namespace SextaFeira.Application.Agent;

/// <summary>
/// Modelo pequeno às vezes ESCREVE a chamada ("get_weather{}") em vez de fazê-la. Isso ia para a voz e, uma vez no
/// histórico, ele passava a imitar a si mesmo. Este filtro tira o nome interno do texto enquanto ele chega e guarda a
/// chamada, para o agente executá-la pelo caminho normal (com as mesmas confirmações).
/// </summary>
public sealed partial class WrittenCalls
{
    /// <param name="ArgumentsJson">Nulo quando não deu para entender os argumentos.</param>
    public sealed record Written(string Name, string? ArgumentsJson);

    private readonly (string Text, string Name)[] _forms;
    private string _buffer = "";
    private char _last = '\n';
    private bool _lineHasText;
    private bool _skipping;
    private string _said = "";

    public WrittenCalls(IEnumerable<string> toolNames) =>
        _forms = toolNames.SelectMany(n => n.Contains('_') ? new[] { (n, n), (Regex.Replace(n, "_+", " "), n) } : [(n, n)]).Append(("call:", "")).ToArray();

    public List<Written> Found { get; } = [];
    public bool Dropped { get; private set; }

    /// <summary>Recebe um pedaço e devolve o que já é seguro mostrar e falar.</summary>
    public string Push(string delta) { _buffer += delta; return Drain(final: false); }
    public string Flush() => Drain(final: true);

    private string Drain(bool final)
    {
        var output = "";
        while (_buffer.Length > 0)
        {
            if (_skipping)
            {
                var end = _buffer.IndexOf('\n');
                if (end < 0) { _buffer = ""; break; }
                _buffer = _buffer[end..];
                _skipping = false;
            }
            var (at, length, hold, call) = Next(final);
            if (at < 0) { output += Emit(_buffer); _buffer = ""; break; }
            output += Emit(_buffer[..at]);
            _buffer = _buffer[at..];
            if (hold) break;
            Dropped = true;
            var hadArguments = call?.ArgumentsJson != null || _buffer[..length].TrimEnd().EndsWith('}') || _buffer[..length].TrimEnd().EndsWith(')');
            if (call is { Name.Length: > 0 }) Found.Add(call);
            _buffer = _buffer[length..].TrimStart('`');
            if (hadArguments || call?.Name == "") continue;
            // "Através da ferramenta isso" chegou a ser falado: depois dessa palavra, o que cabe é "certa".
            // "Vou usar get_weather para isso": no meio da frase, troca o nome. No começo da linha ("manage_list clear"), a linha toda é interna.
            if (_lineHasText) output += Emit(_said.EndsWith("ferramenta ", StringComparison.OrdinalIgnoreCase) ? "certa" : "isso"); else _skipping = true;
        }
        return output;
    }

    private string Emit(string text)
    {
        foreach (var c in text) _lineHasText = c != '\n' && (_lineHasText || char.IsLetterOrDigit(c));
        if (text.Length > 0) _last = text[^1];
        _said = (_said + text)[^Math.Min(12, _said.Length + text.Length)..];
        return text;
    }

    private static bool IsWord(char c) => char.IsLetterOrDigit(c) || c == '_';

    private (int At, int Length, bool Hold, Written? Call) Next(bool final)
    {
        for (var i = 0; i < _buffer.Length; i++)
        {
            if (!char.IsAsciiLetter(_buffer[i]) || IsWord(i == 0 ? _last : _buffer[i - 1])) continue;
            var rest = _buffer.AsSpan(i);
            foreach (var (text, name) in _forms)
            {
                if (rest.Length < text.Length)
                {
                    if (!final && text.AsSpan().StartsWith(rest, StringComparison.OrdinalIgnoreCase)) return (i, 0, true, null);
                    continue;
                }
                if (!rest.StartsWith(text, StringComparison.OrdinalIgnoreCase)) continue;
                if (name.Length == 0) return (i, text.Length, false, new Written("", null));
                if (rest.Length > text.Length && IsWord(rest[text.Length])) continue;
                var (end, hold, args) = Arguments(rest[text.Length..].ToString(), final);
                if (hold) return (i, 0, true, null);
                if (args == null && !name.Contains('_')) continue; // "echo" sozinho pode ser só uma palavra
                return (i, text.Length + end, false, new Written(name, args == null ? null : Json(args)));
            }
            // Pode estar no meio de um nome: espera o próximo pedaço (no máximo uma palavra de atraso).
            if (!final && Partial().IsMatch(_buffer[i..])) return (i, 0, true, null);
            // Nome inventado ("check_weather{}"): não há o que executar, mas também não se fala.
            if (Snake().Match(_buffer[i..]) is { Success: true } snake)
            {
                var (end, hold, args) = Arguments(_buffer[(i + snake.Length)..], final);
                if (hold) return (i, 0, true, null);
                if (args != null) return (i, snake.Length + end, false, null);
            }
        }
        return (-1, 0, false, null);
    }

    /// <summary>"{...}" ou "(...)" logo depois do nome.</summary>
    private static (int End, bool Hold, string? Text) Arguments(string after, bool final)
    {
        var start = after.Length - after.TrimStart(' ').Length;
        if (start == after.Length) return (0, !final, null);
        if (after[start] is not ('{' or '(')) return (0, false, null);
        var depth = 0;
        for (var i = start; i < after.Length; i++)
        {
            if (after[i] is '{' or '(') depth++;
            else if (after[i] is '}' or ')' && --depth == 0) return (i + 1, false, after[start..(i + 1)]);
        }
        return (after.Length, !final, after[start..]);
    }

    /// <summary>Aceita o que modelos pequenos escrevem: {city:"X"}, (city="X") e as aspas próprias do Gemma.</summary>
    private static string? Json(string text)
    {
        text = text.Replace("<|\"|>", "\"").Trim();
        if (text.Length < 2) return null;
        if (text[0] == '(') text = "{" + Named().Replace(text[1..^1], "$1$2:") + "}";
        text = BareKey().Replace(text, "$1\"$2\":");
        try
        {
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.ValueKind == JsonValueKind.Object ? doc.RootElement.GetRawText() : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>Limpa conversas salvas antes deste filtro existir: o modelo imita o que está no histórico.</summary>
    public static string Strip(string text) => text.Contains('_') ? Line().Replace(Inline().Replace(text, ""), "").Trim() : text;

    [GeneratedRegex(@"^[a-z]+(?:_[a-z0-9]+)+", RegexOptions.CultureInvariant)] private static partial Regex Snake();
    [GeneratedRegex(@"^[a-z]+(?:_[a-z0-9]*)*\z", RegexOptions.CultureInvariant)] private static partial Regex Partial();
    [GeneratedRegex(@"(^|,\s*)([A-Za-z_]\w*)\s*=")] private static partial Regex Named();
    [GeneratedRegex(@"([{,]\s*)([A-Za-z_]\w*)\s*:")] private static partial Regex BareKey();
    [GeneratedRegex(@"\b[a-z]+(?:_+[a-z0-9]+)+\s*(?:\{[^{}\n]*\}|\([^()\n]*\))")] private static partial Regex Inline();
    [GeneratedRegex(@"^[ \t`]*[a-z]+(?:_+[a-z0-9]+)+\b.*$", RegexOptions.Multiline)] private static partial Regex Line();
}
