namespace SextaFeira.Domain.Agent;

// O que ela pode pedir ao ajudante no computador da pessoa. São ordens prontas: nenhuma leva comando, e nenhuma apaga nem substitui arquivo.

/// <param name="Action">Uma das constantes de <see cref="ComputerActions"/>.</param>
/// <param name="What">O nome do site, programa, pasta ou música.</param>
/// <param name="Place">Onde criar: "documentos", "downloads", "area de trabalho"... Vazio = a pasta dela.</param>
public sealed record ComputerOrder(string Action, string What = "", string Place = "", int Steps = 0);

public static class ComputerActions
{
    public const string Open = "abrir", Music = "musica", Media = "midia", Folder = "pasta", Skills = "skills";
}

/// <summary>Um documento ou uma imagem a criar. Leva um ou dois minutos: o resultado chega depois, em <see cref="MadeResult"/>.</summary>
/// <param name="Kind">"documento" ou "imagem".</param>
/// <param name="Format">docx, pdf, md, txt, html, xlsx ou csv.</param>
/// <param name="Maker">Quem escreve: "claude", "antigravity" ou vazio para o ajudante escolher.</param>
/// <param name="ToDrive">Devolver o arquivo para ela guardar no Google Drive, em vez de deixar no computador.</param>
public sealed record MakeJob(string Id, string Kind, string Request, string Format, string Place, string Maker, bool ToDrive)
{
    public const string Document = "documento", Image = "imagem";
    public static readonly IReadOnlyList<string> Formats = ["docx", "pdf", "md", "txt", "html", "xlsx", "csv"];
}

/// <param name="Text">Pronto para falar.</param>
/// <param name="Path">Onde ficou, para mostrar na tela. Vazio se falhou ou se vai para o Drive.</param>
/// <param name="Content">O arquivo, só quando ele vai para o Drive.</param>
public sealed record MadeResult(string Id, bool Ok, string Text, string Title = "", string Path = "", string Format = "", byte[]? Content = null);

public interface IComputerBridge
{
    bool Connected { get; }
    /// <summary>Por que este aparelho não pode mexer no computador agora, ou nulo se pode.</summary>
    string? RefuseComputer(string? key);
    Task<CompanionReply> ComputerAsync(string? key, ComputerOrder order, CancellationToken ct);
    Task<CompanionReply> MakeAsync(string? key, string? deviceId, MakeJob job, CancellationToken ct);
}
