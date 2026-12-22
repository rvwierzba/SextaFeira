using System.Text;

namespace SextaFeira.Application.Agent;

/// <summary>
/// Tira do texto que está chegando as marcas internas que o modelo copia (&lt;conteudo_externo&gt;, até escrita errada).
/// Resposta falada nunca tem marca; "5 &lt; 10" passa, porque depois do sinal vem espaço ou número.
/// </summary>
public sealed class TagFilter
{
    private const int MaxTag = 40;
    private readonly StringBuilder _tag = new();

    public string Push(string text)
    {
        var visible = new StringBuilder();
        foreach (var c in text)
        {
            if (_tag.Length == 0)
            {
                if (c == '<') _tag.Append(c); else visible.Append(c);
                continue;
            }
            _tag.Append(c);
            if (c == '>') _tag.Clear();
            else if (_tag.Length > MaxTag || !(char.IsLetter(c) || c is '/' or '_' or '-')) { visible.Append(c is '\n' ? "\n" : _tag.ToString()); _tag.Clear(); } // sinal solto no fim da linha é resto de marca
        }
        return visible.ToString();
    }

    /// <summary>O que ficou preso no fim, se não era marca.</summary>
    public string Flush()
    {
        var rest = _tag.Length > 1 ? "" : _tag.ToString();
        _tag.Clear();
        return rest;
    }
}
