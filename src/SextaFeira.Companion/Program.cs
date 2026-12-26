using System.Diagnostics;
using System.Security.Cryptography;
using SextaFeira.Companion;

// Ajudante da Sexta-Feira: roda no computador, fora do container, e chama os programadores de IA na pasta do projeto.
Console.OutputEncoding = System.Text.Encoding.UTF8;
string Option(string name, string fallback) => Array.IndexOf(args, name) is >= 0 and var i && i + 1 < args.Length ? args[i + 1] : fallback;

var root = Path.GetFullPath(Option("--projeto", Directory.GetCurrentDirectory()));
var server = new Uri(Option("--servidor", "http://localhost:5000"));
if (!server.IsLoopback && server.Scheme != Uri.UriSchemeHttps) return Fail("Em outro computador, use um endereço https: a chave do ajudante passaria aberta pela rede.");
if (!Directory.Exists(Path.Combine(root, ".git"))) return Fail($"{root} não é um repositório Git.");

var state = Path.Combine(root, "data", "ajudante"); // fora do git
Directory.CreateDirectory(state);
FileStream onlyOne;
try { onlyOne = new FileStream(Path.Combine(state, "em-uso"), FileMode.Create, FileAccess.Write, FileShare.None); }
catch (IOException) { return Fail("O ajudante já está aberto."); }
using var held = onlyOne;

var keyFile = Path.Combine(state, "chave.txt");
var pair = args.Contains("--parear") || !File.Exists(keyFile);
if (!File.Exists(keyFile))
{
    var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
    if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    await using var writer = new StreamWriter(keyFile, options);
    await writer.WriteAsync(Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
}
var key = (await File.ReadAllTextAsync(keyFile)).Trim();

// As skills ficam numa cópia fora do projeto e das pastas proibidas.
var (shelf, shared) = (new SkillShelf(), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "sexta-feira", "skills"));
IReadOnlyList<IProgrammerCli> programmers = [new ClaudeCli(shared), new AntigravityCli(state, shared)];
var runner = new JobRunner(new Workspace(root), programmers, new ProjectChecks(root, state), state, () => shelf.Lend(shared));
var places = new Places();
var desk = new Desk(places, shelf);
await using var browser = PageBrowser.Find() is { } program ? new PageBrowser(program, Path.Combine(state, "navegador")) : null;
if (browser != null) AppDomain.CurrentDomain.ProcessExit += (_, _) => browser.Close(); // fechar a janela do ajudante não deixa o navegador para trás
await using var companion = new Companion(server, key, runner, programmers, new Updater(root, server), desk, places, shelf, text => Console.WriteLine($"{DateTime.Now:HH:mm:ss}  {text}"), browser);

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
Console.WriteLine($"Ajudante da Sexta-Feira · {root}\nDeixe esta janela aberta. Ctrl+C encerra.");
try { await companion.RunAsync(() => { if (pair) Pair(); return Task.CompletedTask; }, stop.Token); }
catch (OperationCanceledException) { }
return 0;

// O navegador recebe a chave depois do "#", que nunca vai para o servidor nem para o histórico de acessos dele.
void Pair()
{
    var url = $"{server.GetLeftPart(UriPartial.Authority)}/#ajudante={key}";
    Console.WriteLine("Abrindo o navegador para liberar este computador.");
    // A chave só aparece na janela quando a pessoa pede para liberar outro aparelho.
    if (args.Contains("--parear")) Console.WriteLine($"Para liberar outro aparelho, abra a Sexta-Feira nele e acrescente ao endereço: #ajudante={key}");
    try
    {
        using var opened = OperatingSystem.IsWindows() ? Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })
            : Process.Start(OperatingSystem.IsMacOS() ? "open" : "xdg-open", url);
    }
    catch (System.ComponentModel.Win32Exception) { Console.WriteLine($"Abra no navegador: {url}"); }
}

static int Fail(string message) { Console.Error.WriteLine(message); return 1; }
