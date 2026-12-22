using System.Globalization;
using System.Text.RegularExpressions;

namespace SextaFeira.Infrastructure.Tools;

/// <summary>Contas de + - * / ^ e parênteses. O modelo monta a expressão; quem calcula é o código.</summary>
internal sealed class Calculator
{
    private readonly string _s;
    private int _i;
    private int _depth;

    private Calculator(string s) => _s = s;

    public static string Evaluate(string expression)
    {
        var text = expression.Replace(" ", "").Replace("×", "*").Replace("÷", "/").Replace("**", "^").Replace("%", "/100");
        if (text.Length is 0 or > 200) throw new ArgumentException("Conta vazia ou longa demais.");
        // "1.234,5" é brasileiro; "1234.5" é o que o modelo costuma escrever.
        text = text.Contains(',') ? text.Replace(".", "").Replace(',', '.')
            : Regex.Replace(text, @"(?<![\d.])[1-9]\d{0,2}(?:\.\d{3})+(?![\d.])", m => m.Value.Replace(".", "")); // "1.500" é mil e quinhentos
        var c = new Calculator(text);
        var value = c.Sum();
        if (c._i < text.Length) throw new ArgumentException($"Não entendi a conta perto de '{text[c._i]}'.");
        if (!double.IsFinite(value)) throw new ArgumentException("Essa conta não tem resultado.");
        return value.ToString("#,##0.####", CultureInfo.GetCultureInfo("pt-BR"));
    }

    private bool Take(char c) { if (_i >= _s.Length || _s[_i] != c) return false; _i++; return true; }

    private double Sum()
    {
        var v = Product();
        while (true)
            if (Take('+')) v += Product();
            else if (Take('-')) v -= Product();
            else return v;
    }

    private double Product()
    {
        var v = Unary();
        while (true)
            if (Take('*')) v *= Unary();
            else if (Take('/')) v /= Unary();
            else return v;
    }

    private double Unary()
    {
        if (++_depth > 100) throw new ArgumentException("Conta complicada demais.");
        try { return Take('-') ? -Unary() : Power(); }
        finally { _depth--; }
    }

    private double Power() { var v = Atom(); return Take('^') ? Math.Pow(v, Unary()) : v; }

    private double Atom()
    {
        if (Take('('))
        {
            var v = Sum();
            return Take(')') ? v : throw new ArgumentException("Faltou fechar um parêntese.");
        }
        var start = _i;
        while (_i < _s.Length && (char.IsAsciiDigit(_s[_i]) || _s[_i] == '.')) _i++;
        return double.TryParse(_s[start.._i], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n)
            ? n : throw new ArgumentException("Use só números e + - * / ^ ( ).");
    }
}
