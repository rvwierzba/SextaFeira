namespace SextaFeira.Domain.Agent;

// A janela de navegador dentro dela: a pessoa vê a página, e as duas a operam. No celular é um navegador do Android; na web, um
// navegador do computador comandado pelo ajudante. As ordens são estas, prontas: nenhuma leva código.

/// <param name="Text">O endereço, o nome do que clicar, o que escrever ou de onde continuar a leitura.</param>
/// <param name="Value">Em que campo escrever.</param>
/// <param name="Sure">A pessoa já confirmou o clique que compra, envia ou apaga.</param>
public sealed record PageOrder(string Action, string Text = "", string Value = "", bool Sure = false);

public static class PageActions
{
    /// <summary>O que os botões da janela podem pedir.</summary>
    public static readonly IReadOnlyList<string> Buttons = ["voltar", "recarregar", "aumentar", "diminuir", "fechar"];

    public const string Open = "abrir", Close = "fechar", Down = "descer", Up = "subir", Top = "topo", Bottom = "fim", Back = "voltar", Forward = "avancar", Reload = "recarregar",
        Click = "clicar", Type = "escrever", Search = "pesquisar", Read = "ler", Numbers = "numerar", Wide = "aumentar", Narrow = "diminuir";
}

/// <param name="Text">Um motivo para falar quando não deu, ou o texto da página em <see cref="PageActions.Read"/>.</param>
/// <param name="Ask">O botão compra, envia ou apaga: o nome dele, para perguntar antes.</param>
/// <param name="Next">Onde a leitura parou; zero se acabou.</param>
public sealed record PageReply(bool Ok, string Text = "", string Url = "", string? Ask = null, int Next = 0);

/// <summary>O que a tela mostra em volta da página.</summary>
public sealed record PageView(bool Open, string Url = "", string Title = "", bool Loading = false, bool Wide = false);

/// <summary>Toque, roda do mouse e teclado da pessoa na janela da web. Não é gravado em lugar nenhum.</summary>
/// <param name="Kind">toque, roda, texto ou tecla.</param>
public sealed record PageInput(string Kind, double X = 0, double Y = 0, double Delta = 0, string Text = "");

public interface IPageWindow
{
    bool IsOpen { get; }
    string? Refuse(string? key);
    Task<PageReply> DoAsync(string? key, PageOrder order, CancellationToken ct);
}

/// <summary>Um navegador de verdade, sem inteligência: abre, roda o que <c>PageScript</c> monta e avisa o que mudou.</summary>
public interface IPageShell
{
    PageView View { get; }
    event Action<PageView>? Changed;
    /// <summary>Onde a tela reservou o espaço da página, nas medidas dela. Largura zero: escondida.</summary>
    void Place(double x, double y, double width, double height);
    Task OpenAsync(string url, CancellationToken ct);
    /// <summary>O texto que o código da página devolveu, ou nulo se ela não respondeu.</summary>
    Task<string?> EvalAsync(string script, CancellationToken ct);
    /// <summary>Falso se não há para onde voltar.</summary>
    Task<bool> BackAsync(CancellationToken ct);
    void Resize(bool wide);
    void Close();
}
