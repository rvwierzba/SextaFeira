using System.Collections.Concurrent;
using System.Text.Json;
using SextaFeira.Android;
using SextaFeira.Infrastructure.Storage;
using SextaFeira.Infrastructure.Voice;
using Xunit;

namespace SextaFeira.Tests;

/// <summary>A sessão do aplicativo, sem modelo baixado: o canal com a tela precisa funcionar assim mesmo.</summary>
[Collection("dados")]
public sealed class AppSessionTests : IDisposable
{
    private readonly string _before = DataPaths.Root;
    private readonly string _folder = Directory.CreateTempSubdirectory("sexta-app-teste").FullName;
    private readonly ConcurrentQueue<JsonElement> _sent = new();
    private readonly Phone _phone;
    private readonly AppSession _session;

    public AppSessionTests()
    {
        _phone = new Phone(Path.Combine(_folder, "atualizacao"));
        _session = new AppSession(new Brain(Path.Combine(_folder, "dados"), Path.Combine(_folder, "modelos"), _folder, _phone), _phone,
            text => _sent.Enqueue(JsonDocument.Parse(text).RootElement.Clone()));
    }

    private sealed class Phone(string updates) : IPhone
    {
        public string Version => "0.2.0";
        public string Name => "Teste";
        public string UpdateFolder => updates;
        public bool UnmeteredNetwork => false;
        public long FreeDisk => 0;
        public long FreeMemoryMb => 0;
        public string Copied { get; private set; } = "";
        public long MemoryOfMb(int? process) => 0;
        public void KeepAwake(bool on) { }
        public void Copy(string text) => Copied = text;
        public List<string> Opened { get; } = [];
        public void Open(string url) => Opened.Add(url);
        public void StayAlive(bool on) => Awake = on;
        public bool Awake { get; private set; }
        public bool OpenApp(string name) { if (name != "youtube") return false; Opened.Add("app:" + name); return true; }
        public List<string> Keys { get; } = [];
        public void MediaKey(string action) => Keys.Add(action);
        private int _volume = 50;
        public int Volume(int? set = null) => _volume = set ?? _volume;
        public bool PlayInSpotify(string query) { Keys.Add("toca " + query); return true; }
        public List<PhoneExit> Closed { get; } = [];
        public IReadOnlyList<PhoneExit> Exits => Closed;
        public IReadOnlyList<ISystemEar> SystemEars { get; set; } = [];
        public ISystemVoice? SystemVoice => null;
        public void Install(string package) => throw new InvalidOperationException("não devia instalar");
    }

    private Task Ask(int id, string method, params object[] args) => _session.ReceiveAsync(JsonSerializer.Serialize(new { id, method, args }));
    private JsonElement Reply(int id) => _sent.Single(m => m.TryGetProperty("id", out var i) && i.GetInt32() == id);
    private IEnumerable<JsonElement> Events(string name) => _sent.Where(m => m.TryGetProperty("event", out var e) && e.GetString() == name).Select(m => m.GetProperty("data"));

    [Fact]
    public async Task Toda_mensagem_enviada_tem_resposta_desde_a_primeira()
    {
        for (var i = 1; i <= 50; i++) await Ask(i, "SendText", "oi");
        for (var wait = 0; wait < 100 && Events("notice").Count() < 50; wait++) await Task.Delay(20);
        Assert.Equal(50, Events("notice").Count()); // sem modelo, ela avisa; nenhuma mensagem some em silêncio
    }

    [Fact]
    public async Task Responde_ao_que_a_tela_pergunta_e_recusa_o_que_o_aplicativo_nao_tem()
    {
        await Ask(1, "Api", "GET", "/api/conversations");
        await Ask(2, "Api", "PUT", "/api/settings");
        await Ask(3, "OpenConversation", "../../segredo");
        await Ask(4, "SetMicState", true);
        Assert.Equal(200, Reply(1).GetProperty("data").GetProperty("status").GetInt32());
        Assert.Equal(404, Reply(2).GetProperty("data").GetProperty("status").GetInt32());
        Assert.False(Reply(3).GetProperty("data").GetBoolean());
        Assert.False(Reply(4).TryGetProperty("error", out _));
    }

    [Fact]
    public async Task Sem_espaco_nao_baixa_e_sem_versao_nova_nao_instala()
    {
        await Ask(1, "DownloadModel");
        for (var wait = 0; wait < 100 && !Events("appModel").Any(); wait++) await Task.Delay(20);
        Assert.Contains("Falta espaço", Events("appModel").Last().GetProperty("message").GetString());
        await Ask(2, "InstallUpdate"); // Phone.Install lançaria
        Assert.False(Reply(2).TryGetProperty("error", out _));
    }

    [Fact]
    public async Task Guarda_o_nome_e_copia_medidas_sem_a_conversa()
    {
        await Ask(1, "SaveName", new string('a', 60));
        await Ask(2, "SendText", "segredo meu");
        await Ask(3, "AppInfo");
        await Ask(4, "CopyReport");
        Assert.Equal(40, Reply(3).GetProperty("data").GetProperty("userName").GetString()!.Length);
        Assert.Contains("0.2.0", _phone.Copied);
        Assert.DoesNotContain("segredo meu", _phone.Copied);
    }

    [Fact]
    public void Fechar_no_meio_da_carga_nao_e_defeito_e_so_a_segunda_queda_para_de_tentar()
    {
        SpeechFiles();
        File.WriteAllText(Path.Combine(DataPaths.Root, "carregando-voz"), "");
        _phone.Closed.Add(new(DateTime.UtcNow, "UserRequested", false, 900));
        _ = _session.StartAsync(); // a pessoa fechou cedo: carrega de novo, sem reclamar
        Assert.Equal("loading", Events("appVoice").First().GetProperty("phase").GetString());
    }

    [Theory]
    [InlineData(false, "loading")]
    [InlineData(true, "error")]
    public void Queda_de_verdade_tenta_mais_uma_vez_e_depois_espera_a_pessoa(bool second, string phase)
    {
        SpeechFiles();
        File.WriteAllText(Path.Combine(DataPaths.Root, "carregando-voz"), "");
        if (second) File.WriteAllText(Path.Combine(DataPaths.Root, "voz-caiu"), "");
        _phone.Closed.Add(new(DateTime.UtcNow, "LowMemory", true, 1700));
        _ = _session.StartAsync();
        Assert.Equal(phase, Events("appVoice").First().GetProperty("phase").GetString());
    }

    [Fact]
    public async Task Microfone_abre_com_o_ouvido_ja_aprovado_mesmo_que_a_voz_nao_carregue()
    {
        SpeechFiles(); // arquivos vazios: nem a voz nem o ouvido leve carregam
        var ear = new GemmaTests.Ear(() => "que horas são", online: true);
        _phone.SystemEars = [ear];
        File.WriteAllText(Path.Combine(DataPaths.Root, "ouvido-aprovado"), "0.2.0 de teste");
        _ = _session.StartAsync();
        for (var wait = 0; wait < 300 && !Events("appVoice").Any(v => v.GetProperty("phase").GetString() == "error"); wait++) await Task.Delay(20);
        Assert.Contains("Pode falar comigo", Events("appVoice").Last().GetProperty("message").GetString());
        Assert.True(Events("appEar").Last().GetProperty("ready").GetBoolean());
        Assert.True(Events("appEar").Last().GetProperty("live").GetBoolean());
        await Ask(1, "SendAudio", Convert.ToBase64String(new byte[6400]), true);
        await Ask(2, "SendAudio", Convert.ToBase64String(new byte[3200]), false);
        Assert.Equal((1, 9600), (ear.Opened, ear.Bytes));
        Assert.Equal("que horas", Events("partial").Last().GetString()); // a legenda sai enquanto a pessoa fala
        await Ask(3, "SetGoogleEar", false); // com o Google desligado, o som não vai mais para ele
        Assert.False(Events("appEar").Last().GetProperty("live").GetBoolean());
        await Ask(4, "SendAudio", Convert.ToBase64String(new byte[3200]), true);
        Assert.Equal(1, ear.Opened);
    }

    [Fact]
    public async Task Ouvido_ao_vivo_que_falha_descansa_e_volta_o_daqui()
    {
        using var phone = new PhoneEar();
        var ear = new GemmaTests.Ear(() => throw new InvalidOperationException("sem internet"));
        phone.UseSystem(ear);
        await Assert.ThrowsAsync<InvalidOperationException>(() => phone.FinishLiveAsync(phone.OpenLive(_ => { })!, 3));
        Assert.Null(phone.OpenLive(_ => { }));
        // A mesma fala é ouvida de novo pelo ouvido daqui (que este teste não carrega), sem insistir no que falhou.
        await Assert.ThrowsAsync<InvalidOperationException>(() => phone.TranscribeAsync(new byte[3200]));
        Assert.Equal(1, ear.Opened);
    }

    private static void SpeechFiles()
    {
        foreach (var (folder, files) in new[] { (ErinomeVoice.Folder, ErinomeVoice.Files), (LightEar.Folder, LightEar.Files) })
        {
            Directory.CreateDirectory(folder);
            foreach (var f in files) { using var empty = File.Create(Path.Combine(folder, f.FileName)); empty.SetLength(f.Size); }
        }
    }

    [Fact]
    public void Ouvido_grande_so_e_deixado_de_lado_na_segunda_queda_e_a_versao_nova_tenta_de_novo()
    {
        AppSession.BestEarFell("0.4.0");
        Assert.False(AppSession.OnlyLight("0.4.0")); // a pessoa pode ter fechado
        AppSession.BestEarFell("0.4.0");
        Assert.True(AppSession.OnlyLight("0.4.0"));
        Assert.False(AppSession.OnlyLight("0.4.1"));
        AppSession.BestEarFell("0.4.1");
        Assert.False(AppSession.OnlyLight("0.4.1"));
    }

    [Fact]
    public async Task Depois_de_cair_usa_so_o_essencial_e_conta_nas_medidas()
    {
        _phone.Closed.Add(new(DateTime.UtcNow.AddDays(-1), "LowMemory", true, 1600)); // de antes desta versão: não conta
        _ = _session.StartAsync();
        await Ask(1, "CopyReport");
        Assert.DoesNotContain("modo leve", _phone.Copied);
        _phone.Closed.Insert(0, new(DateTime.UtcNow, "LowMemory", true, 1700));
        _ = _session.StartAsync();
        await Ask(2, "CopyReport");
        Assert.Contains("1700 MB", _phone.Copied);
        Assert.Contains("modo leve", _phone.Copied);
    }

    [Fact]
    public async Task A_tela_do_gemma_e_a_mesma_da_web_e_chave_ruim_nao_fica_guardada()
    {
        await Ask(1, "Api", "GET", "/api/status", "");
        var status = Reply(1).GetProperty("data").GetProperty("body");
        Assert.False(status.GetProperty("cloudBrain").GetBoolean());
        await Ask(2, "Api", "PUT", "/api/brain/gemma", """{"key":"curta"}""");
        Assert.Equal(400, Reply(2).GetProperty("data").GetProperty("status").GetInt32());
        Assert.Contains("chave", Reply(2).GetProperty("data").GetProperty("body").GetProperty("error").GetString());
    }

    [Fact]
    public async Task Fala_sem_modelo_avisa_em_vez_de_sumir()
    {
        await Ask(1, "SendUtterance", Convert.ToBase64String(new byte[32000]), false);
        Assert.Contains("não está pronto", Events("notice").Single().GetString());
    }

    [Fact]
    public async Task Servicos_e_musica_atendem_a_mesma_tela_da_web()
    {
        JsonElement Body(int id) => Reply(id).GetProperty("data").GetProperty("body");
        await Ask(1, "Api", "GET", "/api/connections", "");
        Assert.Contains(Body(1).GetProperty("services").EnumerateArray(), s => s.GetProperty("id").GetString() == "spotify");
        await Ask(2, "Api", "POST", "/api/connections/receive", """{"pass":"lixo"}""");
        Assert.Equal(400, Reply(2).GetProperty("data").GetProperty("status").GetInt32());
        await Ask(3, "Api", "POST", "/api/connections/receive", JsonSerializer.Serialize(new { pass = """{"s":{"spotify":{"clientId":"abc"}}}""" }));
        Assert.Contains("Falta entrar na conta: Spotify", Body(3).GetProperty("message").GetString());
        await Ask(4, "Api", "POST", "/api/connections/inventado", "{}");
        Assert.Equal(404, Reply(4).GetProperty("data").GetProperty("status").GetInt32());
        await Ask(5, "Api", "GET", "/api/player", "");
        Assert.Equal(JsonValueKind.Null, Body(5).GetProperty("now").ValueKind);
        await Ask(6, "Api", "POST", "/api/player", """{"action":"volume","amount":30}"""); // sem o Spotify, é a música do celular
        await Ask(7, "Api", "POST", "/api/player", """{"action":"next"}""");
        await Ask(8, "Api", "POST", "/api/player", """{"action":"formatar"}""");
        Assert.Equal((30, "next"), (_phone.Volume(), _phone.Keys.Single()));
        Assert.Equal(400, Reply(8).GetProperty("data").GetProperty("status").GetInt32());
    }

    public void Dispose()
    {
        _session.Dispose();
        // A carga em andamento apaga a marca dela ao parar; já com a pasta do teste seguinte, apagaria a dele.
        for (var i = 0; i < 100 && Events("appVoice").LastOrDefault() is { ValueKind: JsonValueKind.Object } v && v.GetProperty("phase").GetString() == "loading" && File.Exists(Path.Combine(DataPaths.Root, "carregando-voz")); i++) Thread.Sleep(50);
        DataPaths.Initialize(_before);
        // A carga da voz pode ainda estar largando um arquivo.
        for (var i = 0; ; i++)
            try { Directory.Delete(_folder, recursive: true); return; }
            catch (IOException) when (i < 50) { Thread.Sleep(100); }
    }
}
