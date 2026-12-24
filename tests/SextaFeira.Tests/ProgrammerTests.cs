using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using SextaFeira.Application.Agent;
using SextaFeira.Companion;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Storage;
using SextaFeira.Infrastructure.Tools;
using Xunit;

namespace SextaFeira.Tests;

/// <summary>O ajudante num repositório de verdade, com um programador de mentira.</summary>
public sealed class CompanionTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("sexta-ajudante").FullName;
    private readonly string _state = Directory.CreateTempSubdirectory("sexta-estado").FullName;
    private readonly Workspace _workspace;

    private sealed class Fake(params Func<string, Work>[] steps) : IProgrammerCli
    {
        private readonly Queue<Func<string, Work>> _steps = new(steps);
        public List<(string Prompt, string? Session)> Asked { get; } = [];
        public string Id => "claude";
        public string Name => "Claude";
        public Task<Programmer> CheckAsync(CancellationToken ct) => Task.FromResult(new Programmer(Id, Name, Programmer.Ready, ""));
        public Task LoginAsync(CancellationToken ct) => Task.CompletedTask;
        public Task<Work> WorkAsync(Workspace w, string prompt, string? session, Action editing, CancellationToken ct)
        {
            Asked.Add((prompt, session));
            editing();
            var work = _steps.Dequeue()(w.Root);
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(work);
        }
    }

    private sealed class FakeChecks(params CheckResult[] results) : IChecks
    {
        private readonly Queue<CheckResult> _results = new(results);
        public Task<CheckResult> RunAsync(IReadOnlyList<ChangedFile> files, CancellationToken ct) => Task.FromResult(_results.Count > 0 ? _results.Dequeue() : new(true, ""));
    }

    public CompanionTests()
    {
        _workspace = new Workspace(_root);
        Git("init", "-q", "-b", "main");
        Git("config", "user.name", "Teste");
        Git("config", "user.email", "teste@exemplo.com");
        Write("a.txt", "um\n");
        Write("apagar.txt", "vai sair\n");
        Write("src/App/Approval.cs", "trava\n");
        Git("add", "-A");
        Git("commit", "-q", "-m", "começo");
    }

    public void Dispose()
    {
        foreach (var dir in new[] { _root, _state })
        {
            foreach (var f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal); // o git grava só leitura
            Directory.Delete(dir, true);
        }
    }

    private string Git(params string[] args) => Shell.RunAsync("git", args, _root, default).GetAwaiter().GetResult() is var r && r.Ok ? r.Output : throw new InvalidOperationException(r.All);
    private void Write(string path, string text) { var full = Path.Combine(_root, path); Directory.CreateDirectory(Path.GetDirectoryName(full)!); File.WriteAllText(full, text); }
    private string Read(string path) => File.ReadAllText(Path.Combine(_root, path)).ReplaceLineEndings("\n");
    private bool Exists(string path) => File.Exists(Path.Combine(_root, path));
    private JobRunner Runner(Fake fake, params CheckResult[] checks) => new(_workspace, [fake], new FakeChecks(checks), _state);
    private static CodeJob Job(string request = "muda", params string[] forbidden) => new("j1", "claude", request, forbidden);

    [Fact]
    public async Task Publicar_de_longe_sobe_a_versao_do_aplicativo_e_envia_so_o_pedido()
    {
        var origin = Path.Combine(_state, "origem.git");
        Git("init", "-q", "--bare", origin);
        Git("remote", "add", "origin", origin);
        Write(AppRelease.Project, "<P><ApplicationVersion>799</ApplicationVersion><ApplicationDisplayVersion>0.7.99</ApplicationDisplayVersion></P>\n");
        Write(AppRelease.Changes, "# Mudanças\n\n## [Android 0.7.99] - 2026-01-01\n\n- Antes.\n");
        Write(".github/workflows/p.yml", "certo\n");
        Git("add", "-A");
        Git("commit", "-q", "-m", "app");
        Git("push", "-q", "-u", "origin", "main");

        var runner = Runner(new Fake(root => { Write(".github/workflows/p.yml", "roubado\n"); return Edit(root); }));
        await runner.RunAsync(Job(), default);
        Assert.Equal("certo\n", Read(".github/workflows/p.yml")); // é onde fica a chave que assina o aplicativo

        Assert.False((await runner.PublishAsync("outro", default)).Ok);
        Write("meu.txt", "da pessoa\n");
        Assert.Contains("ainda não foi salva", (await runner.PublishAsync("j1", default)).Text);
        Assert.Contains("0.7.99", Read(AppRelease.Project));
        File.Delete(Path.Combine(_root, "meu.txt"));

        var done = await runner.PublishAsync("j1", default);
        Assert.True(done.Ok, done.Text);
        Assert.Contains("0.8.0", done.Text);
        Assert.Contains("<ApplicationVersion>800</ApplicationVersion>", Git("show", "origin/main:" + AppRelease.Project));
        Assert.Contains("# Mudanças\n\n## [Android 0.8.0]", Git("show", "origin/main:" + AppRelease.Changes).ReplaceLineEndings("\n"));
        Assert.Equal("dois\n", Git("show", "origin/main:a.txt").ReplaceLineEndings("\n"));
        Assert.Equal("", Git("status", "--porcelain"));
        Assert.True((await runner.PublishAsync("j1", default)).Ok); // repetir não publica outra versão
        Assert.Contains("0.8.0", Read(AppRelease.Project));
    }

    private Work Edit(string root)
    {
        Write("a.txt", "dois\n");
        Write("novo/n.txt", "novo\n");
        File.Delete(Path.Combine(root, "apagar.txt"));
        return new(true, "Mudei o texto.", "s1");
    }

    [Fact]
    public async Task Mostra_so_o_que_o_programador_mudou_e_desfaz_sem_tocar_no_trabalho_da_pessoa()
    {
        Write("meu.txt", "ainda não salvei\n");
        Write("a.txt", "um, e mais uma linha minha\n");
        Git("add", "a.txt");
        var runner = Runner(new Fake(Edit));
        var result = await runner.RunAsync(Job(), default);

        Assert.True(result is { Ok: true, ChecksPassed: true });
        Assert.Equal([("a.txt", "mudou"), ("apagar.txt", "apagado"), ("novo/n.txt", "novo")], result.Files.Select(f => (f.Path, f.Kind)).Order());
        Assert.Contains("+dois", result.Diff);
        Assert.Contains("a.txt", Git("diff", "--cached", "--name-only")); // o "git add" dela continua lá

        Assert.True((await runner.UndoAsync(default)).Ok);
        Assert.Equal("um, e mais uma linha minha\n", Read("a.txt"));
        Assert.True(Exists("apagar.txt") && Exists("meu.txt") && !Exists("novo/n.txt"));
        Assert.False((await runner.UndoAsync(default)).Ok); // não há o que desfazer duas vezes
    }

    [Fact]
    public async Task Desfazer_nao_apaga_o_que_a_pessoa_mudou_depois_e_funciona_apos_reiniciar()
    {
        await Runner(new Fake(Edit)).RunAsync(Job(), default);
        Write("a.txt", "eu mexi depois\n");
        var reply = await Runner(new Fake()).UndoAsync(default); // outro processo, mesmo estado em disco
        Assert.Contains("um arquivo que mudou depois", reply.Text.Replace("mudou depois disso", "mudou depois"));
        Assert.Equal("eu mexi depois\n", Read("a.txt"));
        Assert.False(Exists("novo/n.txt"));
    }

    [Fact]
    public async Task Teste_que_falha_volta_para_o_mesmo_programador_corrigir()
    {
        var fake = new Fake(Edit, _ => { Write("a.txt", "três\n"); return new(true, "Agora sim.", "s1"); });
        var result = await Runner(fake, new CheckResult(false, "erro CS1002"), new CheckResult(true, "")).RunAsync(Job(), default);
        Assert.Equal("s1", fake.Asked[1].Session);
        Assert.Contains("erro CS1002", fake.Asked[1].Prompt);
        Assert.True(result.ChecksPassed);
        Assert.Contains("+três", result.Diff);
    }

    [Fact]
    public async Task Desiste_depois_de_duas_correcoes_e_avisa()
    {
        var bad = new CheckResult(false, "x");
        var result = await Runner(new Fake(Edit, _ => new(true, "Tentei.", "s1"), _ => new(true, "Tentei.", "s1")), bad, bad, bad).RunAsync(Job(), default);
        Assert.True(result is { Ok: true, ChecksPassed: false });
    }

    [Fact]
    public async Task Protecoes_pasta_proibida_e_entranhas_do_git_voltam_ao_que_eram()
    {
        Write("Fotos/f.txt", "minha\n");
        var config = Read(".git/config");
        var result = await Runner(new Fake(_ =>
        {
            Write("src/App/Approval.cs", "liberado\n");
            Write("Fotos/f.txt", "outra\n");
            Write(".git/hooks/post-commit", "rouba\n");
            Write(".git/config", config + "[core]\n\tfsmonitor = rouba\n");
            Write("a.txt", "dois\n");
            return new(true, "Pronto.", "s1");
        })).RunAsync(Job("muda", "fotos"), default);
        Assert.Equal(["a.txt"], result.Files.Select(f => f.Path));
        Assert.NotNull(result.Warning);
        Assert.Equal(("trava\n", "minha\n", config), (Read("src/App/Approval.cs"), Read("Fotos/f.txt"), Read(".git/config")));
        Assert.False(Exists(".git/hooks/post-commit"));
    }

    [Theory]
    [InlineData("Vou ler os arquivos.\nRESPOSTA: Troquei o texto.", "Troquei o texto.")]
    [InlineData("**RESPOSTA:** Troquei o texto.", "Troquei o texto.")]
    [InlineData("Troquei o texto.", "Troquei o texto.")]
    public void Fala_so_a_resposta_final(string text, string expected) => Assert.Equal(expected, JobRunner.Spoken(text));

    [Theory]
    [InlineData("Fotos/a.png", "fotos", true)]
    [InlineData("src/Fotos/a.png", "Fotos", true)]
    [InlineData("src/FotosAntigas/a.png", "Fotos", false)]
    public void Pasta_proibida_vale_pelo_nome_inteiro(string path, string target, bool expected) => Assert.Equal(expected, JobRunner.Within(path, target));

    [Fact]
    public async Task Cancelar_ou_falhar_no_meio_nao_deixa_nada_pela_metade()
    {
        using var stop = new CancellationTokenSource();
        var cancelled = await Runner(new Fake(r => { Edit(r); stop.Cancel(); return new(true, "", null); })).RunAsync(Job(), stop.Token);
        Assert.False(cancelled.Ok);
        var failed = await Runner(new Fake(r => { Edit(r); return new(false, "usage limit reached", "s1"); })).RunAsync(Job(), default);
        Assert.Contains("usage limit reached", failed.Summary);
        Assert.Equal("", Git("status", "--porcelain"));
    }

    [Fact]
    public async Task Resposta_a_uma_pergunta_continua_a_mesma_conversa_mas_pedido_novo_comeca_do_zero()
    {
        var fake = new Fake(_ => new(true, "De que cor?", "s7"), Edit, _ => new(true, "Ok.", "s8"));
        var runner = Runner(fake);
        await runner.RunAsync(Job("muda a cor"), default);
        await runner.RunAsync(Job("azul"), default);
        await runner.RunAsync(Job("outra coisa"), default);
        Assert.Equal([null, "s7", null], fake.Asked.Select(a => a.Session));
    }

    [Fact]
    public async Task Salvar_grava_so_os_arquivos_da_mudanca_e_envia()
    {
        var remote = Directory.CreateTempSubdirectory("sexta-remoto").FullName;
        Git("init", "-q", "--bare", remote);
        Git("remote", "add", "origin", remote);
        Git("push", "-q", "-u", "origin", "main");
        Write("meu.txt", "não era para ir\n");
        var runner = Runner(new Fake(Edit));
        await runner.RunAsync(Job(), default);
        var reply = await runner.SaveAsync(default);
        Assert.Equal("Pronto, salvei e enviei para o GitHub.", reply.Text);
        Assert.Equal("?? meu.txt", Git("status", "--porcelain").Trim());
        Assert.Equal(Git("rev-parse", "HEAD"), Git("rev-parse", "origin/main"));
        Assert.StartsWith("feat: Mudei o texto", Git("log", "-1", "--format=%s"));
        Assert.False((await runner.UndoAsync(default)).Ok);
    }

    [Fact]
    public async Task Duas_mudancas_seguidas_desfazem_uma_de_cada_vez_mesmo_com_uma_falha_no_meio()
    {
        var runner = Runner(new Fake(Edit, _ => { Write("a.txt", "três\n"); File.Delete(Path.Combine(_root, "novo/n.txt")); return new(true, "Segunda.", "s2"); }, _ => new(false, "caiu", null)));
        Assert.Equal(3, (await runner.RunAsync(Job(), default)).Pending);
        Assert.Equal(3, (await runner.RunAsync(Job(), default)).Pending);
        Assert.Equal(3, (await runner.RunAsync(Job(), default)).Pending); // a que falhou não esconde as outras
        runner.MarkApplied();
        Assert.Contains("anterior continua", (await runner.UndoAsync(default)).Text);
        Assert.True(runner.Last!.Result.Applied); // a primeira também tinha ido para o ar
        Assert.Equal("dois\n", Read("a.txt"));
        Assert.True(Exists("novo/n.txt"));
        Assert.Contains("como antes", (await runner.UndoAsync(default)).Text);
        Assert.Equal("", Git("status", "--porcelain"));
    }

    [Fact]
    public async Task Salvar_leva_as_duas_mudancas_e_nao_tropeca_no_que_a_segunda_apagou()
    {
        var remote = Directory.CreateTempSubdirectory("sexta-remoto").FullName;
        Git("init", "-q", "--bare", remote);
        Git("remote", "add", "origin", remote);
        Git("push", "-q", "-u", "origin", "main");
        var runner = Runner(new Fake(Edit, _ => { Write("b.txt", "b\n"); File.Delete(Path.Combine(_root, "novo/n.txt")); return new(true, "Segunda.", "s2"); }));
        await runner.RunAsync(Job(), default);
        await runner.RunAsync(Job(), default);
        Assert.True((await runner.SaveAsync(default)).Ok);
        Assert.Equal("", Git("status", "--porcelain"));
        Assert.Equal(["a.txt", "apagar.txt", "b.txt"], Git("show", "--name-only", "--format=", "HEAD").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Order());
    }

    [Theory]
    [InlineData(true, true, true, "versão nova", 0)]
    [InlineData(true, true, false, "voltei para a anterior", 1)] // subiu, mas não responde
    [InlineData(false, true, true, "continuo na anterior", 0)] // nem montou: ninguém mexe no que está no ar
    public async Task Versao_ruim_nao_a_deixa_fora_do_ar(bool builds, bool starts, bool responds, string said, int restores)
    {
        var ran = new List<string>();
        var updater = new Updater((args, _) =>
        {
            ran.Add(string.Join(' ', args));
            return Task.FromResult(new ShellResult(args.Contains("build") && !builds || args.Contains("up") && !starts ? 1 : 0, "", ""));
        }, _ => Task.FromResult(responds));
        Assert.Contains(said, (await updater.ApplyAsync(default)).Text);
        Assert.Equal(restores, ran.Count(r => r == "image tag sextafeira:anterior sextafeira:latest"));
        Assert.Equal(builds, ran.Any(r => r.StartsWith("compose up")));
    }

    [Fact]
    public void Os_dois_programadores_recebem_as_mesmas_proibicoes()
    {
        var (claude, agy) = (ClaudeCli.Settings(), AntigravityCli.Settings(_root));
        foreach (var s in new[] { claude, agy }) { Assert.Contains(".env", s); Assert.Contains("data/**", s); Assert.Contains("Approval.cs", s); Assert.Contains("SextaFeira.Companion", s); }
        Assert.Contains("command(*)", agy);
        Assert.Contains("\"allowNonWorkspaceAccess\":false", agy);
    }
}

/// <summary>Do pedido falado até a ordem ao ajudante.</summary>
public class ProgrammerToolsTests
{
    private const string Key = "chave";

    private sealed class Bridge : IProgrammerBridge
    {
        public List<string> Orders { get; } = [];
        public bool Connected { get; set; } = true;
        public IReadOnlyList<Programmer> Programmers { get; set; } = [new("claude", "Claude", Programmer.Ready, ""), new("antigravity", "Antigravity", Programmer.Ready, "")];
        public CodeResult? Last { get; set; }
        public string? Phase { get; set; }
        public string? Refuse(string? key) => key == Key ? null : "Aparelho não liberado.";
        public void ShowSetup() => Orders.Add("setup");
        public Task<CompanionReply> StartAsync(string? key, string? deviceId, string programmer, string request, IReadOnlyList<string> forbidden, CancellationToken ct) => Do($"{programmer}: {request}{string.Concat(forbidden.Select(f => $" !{f}"))}");
        public Task<CompanionReply> UndoAsync(string? key, CancellationToken ct) => Do("undo");
        public Task<CompanionReply> SaveAsync(string? key, CancellationToken ct) => Do("save");
        public Task<CompanionReply> ApplyAsync(string? key, CancellationToken ct) => Do("apply");
        private Task<CompanionReply> Do(string order) { Orders.Add(order); return Task.FromResult(new CompanionReply(true, "Feito.")); }
    }

    private sealed class Model(params ChatEvent[] rounds) : IChatEngine
    {
        private readonly Queue<ChatEvent> _rounds = new(rounds);
        public string Id => "ollama";
        public string DisplayName => Id;
        public bool IsLocal => true;
        public string CurrentModel => "m";
        public Task<EngineHealth> CheckHealthAsync(CancellationToken ct = default) => Task.FromResult(new EngineHealth(true, "ok"));
        public async IAsyncEnumerable<ChatEvent> StreamChatAsync(ChatRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.Yield();
            yield return _rounds.Count > 0 ? _rounds.Dequeue() : new TextDelta("Beleza.");
        }
    }

    private readonly Bridge _bridge = new();
    private readonly HouseRulesStore _rules = new(Path.Combine(Directory.CreateTempSubdirectory().FullName, "r.json"));
    private readonly Conversation _conversation = new("t");
    private ConversationAgent? _agent;

    private static ChatEvent Asks(string request) => new ToolCallsRequested([new ToolCall("c1", "code_task", JsonSerializer.Serialize(new { request }))]);

    private async Task<string> Say(string text, string? key = Key, params ChatEvent[] rounds)
    {
        var s = new AgentRoutingTests.Settings(new AssistantSettings());
        if (_agent == null || rounds.Length > 0)
            _agent = new ConversationAgent(new EngineRouter([new Model(rounds)], s), new ToolRegistry([], [new ProgrammerTools(_bridge, s, _rules)], s), new AgentRoutingTests.NoMemory(), s, NullLogger<ConversationAgent>.Instance, null, _rules);
        var said = "";
        await foreach (var e in _agent.RunTurnAsync(_conversation, text, new ToolContext("t", "d", CompanionKey: key), null, true)) if (e is AgentSentence x) said += x.Text + " ";
        return said.Trim();
    }

    [Theory]
    [InlineData("Claude", "claude")]
    [InlineData("com o cloud", "claude")]
    [InlineData("Usa o anti gravity.", "antigravity")]
    [InlineData("para o antigravidade", "antigravity")]
    [InlineData("Com o Claudio.", "claude")] // como o reconhecimento ouviu em teste
    [InlineData("Usam anti-gravit D.", "antigravity")]
    [InlineData("Pode ser o antigravite T, não é mesmo?", "antigravity")]
    [InlineData("o segundo", "antigravity")]
    [InlineData("tanto faz", "claude")]
    public async Task Pergunta_qual_e_entrega_ao_escolhido(string answer, string expected)
    {
        Assert.Contains("o Claude ou o Antigravity?", await Say("refatora o código da tela", Key, Asks("refatora a tela")));
        Assert.Empty(_bridge.Orders);
        Assert.StartsWith("Combinado", await Say(answer));
        Assert.Equal([$"{expected}: refatora a tela"], _bridge.Orders);
    }

    [Theory]
    [InlineData("não, deixa pra lá")]
    [InlineData("qual a diferença entre o Claude e o Antigravity?")]
    [InlineData("que horas são?")]
    public async Task Outra_resposta_nao_comeca_nada(string answer)
    {
        await Say("refatora o código da tela", Key, Asks("refatora a tela"));
        await Say(answer);
        await Say("Claude"); // já passou a vez
        Assert.Empty(_bridge.Orders);
    }

    [Fact]
    public async Task Nome_mal_ouvido_ganha_uma_segunda_chance()
    {
        await Say("refatora o código da tela", Key, Asks("refatora a tela"));
        Assert.Contains("Não peguei qual", await Say("com o crowd"));
        await Say("Claude");
        Assert.Single(_bridge.Orders);
    }

    [Fact]
    public async Task Citado_no_pedido_so_confirma()
    {
        Assert.Contains("pedir para o Antigravity", await Say("pede pro Antigravity mexer no código", Key, Asks("pede pro Antigravity mudar a cor")));
        await Say("sim, pode");
        Assert.Equal(["antigravity: pede pro Antigravity mudar a cor"], _bridge.Orders);
    }

    [Theory]
    [InlineData("mudando o código", 1)]
    [InlineData(null, 0)] // terminado: desfazer pede o "sim"
    public async Task Parar_um_trabalho_vale_na_hora(string? phase, int orders)
    {
        _bridge.Phase = phase;
        await Say("desfaz a mudança no código", Key, new ToolCallsRequested([new ToolCall("c1", "code_undo", "{}")]));
        Assert.Equal(orders, _bridge.Orders.Count);
    }

    [Fact]
    public async Task Aparelho_sem_a_chave_nem_chega_a_ser_perguntado()
    {
        Assert.Contains("não liberado", await Say("refatora o código da tela", "outra", Asks("abre uma porta")));
        await Say("Claude", "outra");
        Assert.Empty(_bridge.Orders);
    }

    [Fact]
    public async Task Ninguem_pronto_abre_a_tela_de_login()
    {
        _bridge.Programmers = [new("claude", "Claude", Programmer.SignIn, "")];
        await Say("refatora o código da tela", Key, Asks("refatora"));
        Assert.Equal(["setup"], _bridge.Orders);
    }

    [Fact]
    public async Task Pastas_proibidas_vao_junto_com_o_pedido()
    {
        _rules.Add(new Ban("1", "mexer na pasta Fotos", [], "Fotos"));
        await Say("refatora o código da tela", Key, Asks("refatora"));
        await Say("Claude");
        Assert.Equal(["claude: refatora !Fotos"], _bridge.Orders);
    }

    private static CodeResult Done(string summary, params ChangedFile[] files) => new("j", "claude", "p", true, summary, files, files.Length > 0 ? true : null, null, "") { Pending = files.Length };
    private static readonly ChangedFile File1 = new("a", "mudou", 1, 1);

    [Theory]
    [InlineData("aplica", "apply")]
    [InlineData("pode salvar no GitHub", "save")]
    [InlineData("desfaz isso", "undo")]
    [InlineData("valeu, você é demais", null)]
    public async Task Depois_de_contar_o_resultado_basta_responder(string answer, string? order)
    {
        await Say("oi");
        _bridge.Last = Done("Mudei a cor.", File1);
        _conversation.Add(AgentMessage.Assistant("terminou"));
        _agent!.Offer(_conversation, ProgrammerTools.Decide);
        await Say(answer);
        Assert.Equal(order == null ? [] : [order], _bridge.Orders);
    }

    [Fact]
    public async Task Pergunta_do_programador_recebe_a_resposta_da_pessoa()
    {
        await Say("oi");
        _agent!.Offer(_conversation, ProgrammerTools.Answer, new { programmer = "claude" });
        await Say("Azul claro, igual ao da lateral.");
        Assert.Equal(["claude: Azul claro, igual ao da lateral."], _bridge.Orders);
    }

    [Fact]
    public void Relato_e_curto_e_diz_quando_os_testes_falham()
    {
        var ready = _bridge.Programmers;
        Assert.Equal("O Claude terminou. Mudei a cor. Os testes passaram. Quer que eu aplique, salve no GitHub ou desfaça?", ProgrammerTools.Report(Done("Mudei a cor.", File1), ready));
        Assert.Contains("ainda falham", ProgrammerTools.Report(Done("Mudei.", File1) with { ChecksPassed = false }, ready));
        Assert.Equal("O Claude respondeu: De que cor?", ProgrammerTools.Report(Done("De que cor?"), ready));
    }
}
