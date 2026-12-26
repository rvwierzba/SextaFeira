namespace SextaFeira.Domain.Agent;

// O que a Sexta-Feira e o ajudante (o programa que roda no computador, fora do container) dizem um ao outro.

/// <summary>Um programador de IA instalado no computador da pessoa.</summary>
/// <param name="State">"pronto", "entrar" (falta login) ou "instalar".</param>
public sealed record Programmer(string Id, string Name, string State, string Detail)
{
    public const string Ready = "pronto", SignIn = "entrar", Install = "instalar";
}

/// <param name="Key">Segredo do ajudante. Só um aparelho que também o tem pode pedir mudanças.</param>
/// <param name="Phase">O que está fazendo agora; nulo se está livre.</param>
public sealed record CompanionHello(string Key, string Machine, IReadOnlyList<Programmer> Programmers, CodeResult? Last, string? Phase, string? Repository = null, bool Pages = false);

/// <param name="Forbidden">Pastas e arquivos em que a pessoa proibiu mexer.</param>
public sealed record CodeJob(string Id, string Programmer, string Request, IReadOnlyList<string> Forbidden);

/// <param name="Kind">"novo", "mudou" ou "apagado".</param>
public sealed record ChangedFile(string Path, string Kind, int Added, int Removed);

/// <param name="ChecksPassed">Nulo quando não havia o que testar.</param>
/// <param name="Warning">Algo que a pessoa precisa saber antes de aplicar.</param>
/// <param name="Pending">Arquivos ainda não salvos, contando as mudanças anteriores.</param>
public sealed record CodeResult(string JobId, string Programmer, string Request, bool Ok, string Summary, IReadOnlyList<ChangedFile> Files,
    bool? ChecksPassed, string? Warning, string Diff, bool Applied = false, bool Saved = false, int Pending = 0);

/// <summary>Resposta curta do ajudante a uma ordem, pronta para falar.</summary>
public sealed record CompanionReply(bool Ok, string Text);

public static class ProjectGuards
{
    /// <summary>O que a impede de fazer estrago. Nem ela nem os programadores mudam: só a pessoa, no editor.</summary>
    public static readonly IReadOnlyList<string> Untouchable =
        ["Approval.cs", "HouseRules.cs", "ExternalContent.cs", "CodeTools.cs", "HouseRulesTools.cs", "LearningStores.cs", "LocalAccessMiddleware.cs", "PublicOnlyHandler.cs",
         "ProgrammerContracts.cs", "ProgrammerTools.cs", "ProgrammerBridge.cs", "ComputerContracts.cs", "ComputerTools.cs", "BackupService.cs", "RemoteCode.cs"];

    /// <summary>Coração da conversa: quase toda melhoria passa por aqui, mas é também onde o "sim" é cobrado. Muda, com aviso.</summary>
    public const string Sensitive = "ConversationAgent.cs";

    /// <summary>O próprio ajudante, que roda fora do container.</summary>
    public const string CompanionFolder = "src/SextaFeira.Companion";

    /// <summary>O que o GitHub executa ao receber uma mudança, com a chave que assina o aplicativo.</summary>
    public const string WorkflowFolder = ".github";
}

/// <summary>A ligação com o ajudante, do lado dela. A chave vem do aparelho que fez o pedido.</summary>
public interface IProgrammerBridge
{
    bool Connected { get; }
    IReadOnlyList<Programmer> Programmers { get; }
    CodeResult? Last { get; }
    string? Phase { get; }
    /// <summary>Por que este aparelho não pode pedir mudanças agora, ou nulo se pode.</summary>
    string? Refuse(string? key);
    /// <summary>Mostra na tela como entrar ou instalar um programador.</summary>
    void ShowSetup();
    Task<CompanionReply> StartAsync(string? key, string? deviceId, string programmer, string request, IReadOnlyList<string> forbidden, CancellationToken ct);
    Task<CompanionReply> UndoAsync(string? key, CancellationToken ct);
    Task<CompanionReply> SaveAsync(string? key, CancellationToken ct);
    Task<CompanionReply> ApplyAsync(string? key, CancellationToken ct);
}
