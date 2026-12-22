using System.Text;
using SextaFeira.Domain.Agent;

namespace SextaFeira.Infrastructure.Engines;

/// <summary>
/// Modelos pequenos às vezes escrevem a chamada de ferramenta como texto JSON. Enquanto a resposta começar assim, o texto
/// fica retido: JSON nunca é lido em voz alta, e a chamada é recuperada no fim.
/// </summary>
internal sealed class WrittenJsonGuard(IReadOnlyList<ToolSpec> tools)
{
    private readonly StringBuilder _held = new();
    private bool _holding = tools.Count > 0;

    /// <summary>O que já pode ser mostrado, ou nulo se ainda não dá para saber.</summary>
    public string? Feed(string text)
    {
        if (!_holding) return text;
        _held.Append(text);
        var so = _held.ToString();
        if (so.TrimStart() is "" or ['{', ..] || IsArray(so.TrimStart()) || so.TrimStart().StartsWith("<|python_tag|>")) return null;
        _holding = false;
        _held.Clear();
        return so;
    }

    /// <summary>Fim da resposta: a chamada recuperada, ou o texto que não era JSON. JSON desconhecido é descartado.</summary>
    public string? Finish(out ToolCall? call)
    {
        call = null;
        if (_held.Length == 0) return null;
        var text = _held.ToString();
        if (OllamaEngine.TryParseTextToolCall(text, tools, out var found)) { call = found; return null; }
        var t = text.Trim();
        var json = (t.StartsWith('{') && t.EndsWith('}')) || (IsArray(t) && t.EndsWith(']')) || t.StartsWith("<|python_tag|>");
        return json ? null : text;
    }

    /// <summary>"[{" é chamada de ferramenta; "[IGNORAR]" é uma resposta.</summary>
    private static bool IsArray(string t) => t.Length > 0 && t[0] == '[' && t[1..].TrimStart() is "" or ['{', ..];
}
