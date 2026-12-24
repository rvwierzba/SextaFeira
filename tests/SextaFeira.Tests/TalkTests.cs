using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Logging.Abstractions;
using SextaFeira.Application.Agent;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Realtime;
using SextaFeira.Infrastructure.Storage;
using SextaFeira.Infrastructure.Voice;
using Xunit;

namespace SextaFeira.Tests;

/// <summary>A conversa por voz inteira, a mesma na web e no aplicativo: o que foi ouvido entra, texto e som saem.</summary>
[Collection("dados")]
public sealed class TalkTests : IDisposable
{
    private readonly string _before = DataPaths.Root;
    private readonly string _folder = Directory.CreateTempSubdirectory("sexta-conversa").FullName;
    private readonly Screens _screens = new();
    private readonly Ear _ear = new();
    private readonly AssistantSessionService _talk;

    public TalkTests()
    {
        DataPaths.Initialize(_folder);
        var s = new Settings();
        var agent = new ConversationAgent(new EngineRouter([new Engine()], s), new ToolRegistry([], [], s), new AgentRoutingTests.NoMemory(), s, NullLogger<ConversationAgent>.Instance);
        _talk = new(_screens, () => agent, _ear, new Voice(), s, new FileConversationStore(NullLogger<FileConversationStore>.Instance), NullLogger<AssistantSessionService>.Instance);
        _talk.RegisterAsync("tela", "celular", "Celular", "phone").Wait();
    }

    /// <summary>O "som" é o próprio texto, com zeros até meio segundo.</summary>
    private static byte[] Said(string text) { var pcm = new byte[16000]; Encoding.UTF8.GetBytes(text).CopyTo(pcm, 0); return pcm; }

    private sealed class Ear : ISpeechToText
    {
        public bool IsReady => true;
        public string Status => "";
        public bool IsFast => true;
        public int Heard;
        public Task<TranscriptionResult> TranscribeAsync(ReadOnlyMemory<byte> pcm, CancellationToken ct = default) =>
            Interlocked.Increment(ref Heard) < 0 ? null! : Encoding.UTF8.GetString(pcm.Span).StartsWith("quebra") ? Task.FromException<TranscriptionResult>(new IOException()) : Task.FromResult(new TranscriptionResult(Encoding.UTF8.GetString(pcm.Span).Replace("\0", ""), 0, TimeSpan.Zero));
    }

    private sealed class Voice : ITextToSpeech
    {
        public string Status => "";
        public ChannelReader<byte[]> Speak(string text, CancellationToken ct = default, string language = "pt")
        {
            var c = Channel.CreateUnbounded<byte[]>();
            c.Writer.TryWrite(Encoding.UTF8.GetBytes(text));
            c.Writer.Complete();
            return c.Reader;
        }
    }

    private sealed class Engine : IChatEngine
    {
        public string Id => "ollama";
        public string DisplayName => Id;
        public bool IsLocal => true;
        public string CurrentModel => "m";
        public Task<EngineHealth> CheckHealthAsync(CancellationToken ct = default) => Task.FromResult(new EngineHealth(true, "ok"));
        public async IAsyncEnumerable<ChatEvent> StreamChatAsync(ChatRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.Yield();
            yield return new TextDelta("O mar é azul por causa da luz.");
        }
    }

    private sealed class Settings : ISettingsStore
    {
        public AssistantSettings Current { get; } = new() { ActiveEngine = "ollama" };
        public Task SaveAsync(AssistantSettings settings, CancellationToken ct = default) => Task.CompletedTask;
        public event Action<AssistantSettings>? Changed { add { } remove { } }
    }

    private sealed class Screens : IScreens
    {
        private readonly ConcurrentQueue<(string Name, JsonElement Data)> _seen = new();
        public Task AllAsync(string name, object? data, CancellationToken ct) { _seen.Enqueue((name, JsonSerializer.SerializeToElement(data, JsonSerializerOptions.Web))); return Task.CompletedTask; }
        public Task OneAsync(string connectionId, string name, object? data, CancellationToken ct) => AllAsync(name, data, ct);
        public List<JsonElement> Of(string name) => [.. _seen.Where(e => e.Name == name).Select(e => e.Data)];

        public async Task<JsonElement> WaitAsync(string name)
        {
            for (var i = 0; i < 250; i++) { if (Of(name) is [.., var last]) return last; await Task.Delay(20); }
            throw new TimeoutException(name);
        }
    }

    [Fact]
    public async Task Chamada_por_voz_e_respondida_em_texto_e_som_no_aparelho_que_falou()
    {
        await _talk.HandleUtteranceAsync("tela", Said("Sexta-feira, por que o mar é azul?"), overSpeaker: false);
        var done = await _screens.WaitAsync("assistantDone");
        Assert.Equal("por que o mar é azul?", Assert.Single(_screens.Of("transcript")).GetProperty("text").GetString());
        Assert.Contains("azul", done.GetProperty("text").GetString());
        Assert.Equal(_screens.Of("assistantAudio").Count, done.GetProperty("audioCount").GetInt32());
        Assert.NotEmpty(_screens.Of("assistantAudio"));
        Assert.All(_screens.Of("assistantAudio"), a => Assert.Equal("celular", a.GetProperty("targetDeviceId").GetString()));
    }

    [Fact]
    public async Task Navegador_que_fala_com_a_voz_dele_recebe_o_texto()
    {
        _talk.UseOwnVoice("tela", true);
        await _talk.HandleUtteranceAsync("tela", Said("Sexta-feira, por que o mar é azul?"), overSpeaker: false);
        Assert.Equal(1, (await _screens.WaitAsync("assistantDone")).GetProperty("audioCount").GetInt32());
        var piece = Assert.Single(_screens.Of("assistantAudio"));
        Assert.Contains("azul", piece.GetProperty("text").GetString());
        Assert.False(piece.TryGetProperty("audio", out _));
    }

    [Fact]
    public async Task Conversa_dos_outros_nao_e_com_ela()
    {
        await _talk.HandleUtteranceAsync("tela", Said("Você trouxe o pão que eu pedi?"), overSpeaker: false);
        Assert.False(Assert.Single(_screens.Of("transcript")).GetProperty("accepted").GetBoolean());
        Assert.Empty(_screens.Of("assistantDone"));
    }

    [Fact]
    public async Task O_que_foi_dito_aparece_antes_de_a_pessoa_terminar()
    {
        await _talk.HandlePartialAsync("tela", Said("Sexta-feira, por que"));
        Assert.Equal("Sexta-feira, por que", Assert.Single(_screens.Of("partial")).GetString());
    }

    [Fact]
    public async Task Quem_acabou_de_ligar_o_microfone_nao_precisa_dizer_o_nome()
    {
        await _talk.SetMicStateAsync("tela", true);
        await _talk.HandleUtteranceAsync("tela", Said("Por que o mar é azul?"), overSpeaker: false);
        Assert.True((await _screens.WaitAsync("transcript")).GetProperty("accepted").GetBoolean());
    }

    [Theory]
    [InlineData("Bom dia, Sexta-feira, tudo bem com você?", "Bom dia, tudo bem com você?")]
    [InlineData("Boa noite, sexta-feira.", "Boa noite.")]
    [InlineData("Boa noite de sexta-feira é pra sair", null)]
    [InlineData("Bom dia pra todo mundo", null)]
    public void Cumprimento_antes_do_nome_e_com_ela(string heard, string? command)
    {
        Assert.Equal(command != null, WakeWord.TryStrip(heard, ["Sexta-feira", "sexta"], out var said));
        if (command != null) Assert.Equal(command, said);
    }

    [Fact]
    public async Task Fala_que_terminou_na_pausa_nao_e_ouvida_duas_vezes()
    {
        _talk.HandlePause("tela", Said("Sexta-feira, por que o mar é azul?"));
        await _talk.HandleUtteranceAsync("tela", Said("Sexta-feira, por que o mar é azul?"), overSpeaker: false, paused: true);
        await _screens.WaitAsync("assistantDone");
        Assert.Equal(1, _ear.Heard);
    }

    [Fact]
    public async Task Quem_continua_depois_da_pausa_e_ouvido_inteiro()
    {
        _talk.HandlePause("tela", Said("Sexta-feira, por que"));
        await _talk.HandleUtteranceAsync("tela", Said("Sexta-feira, por que o Gimeil é azul?"), overSpeaker: false);
        Assert.Equal("por que o Gmail é azul?", (await _screens.WaitAsync("transcript")).GetProperty("text").GetString());
    }

    [Fact]
    public async Task Se_a_leitura_da_pausa_falha_ela_ouve_de_novo()
    {
        _talk.HandlePause("tela", Said("quebra"));
        await _talk.HandleUtteranceAsync("tela", Said("Sexta-feira, por que o mar é azul?"), overSpeaker: false, paused: true);
        Assert.True((await _screens.WaitAsync("transcript")).GetProperty("accepted").GetBoolean());
    }

    [Theory]
    [InlineData(2.0, 80, 4)]    // com folga, começa logo
    [InlineData(1.1, 80, 11)]   // no limite, junta um pouco
    [InlineData(0.5, 80, 48)]   // aparelho lento: espera o bastante para não engasgar no meio
    [InlineData(0.1, 80, 79)]
    [InlineData(0.5, 2, 11)]
    public void Voz_junta_mais_som_quando_o_aparelho_e_lento(double speed, int letters, int frames) => Assert.Equal(frames, ErinomeVoice.FramesBeforePlaying(speed, letters));

    [Fact] // uma soma digitada errada só aparecia em instalação nova: o arquivo já baixado não é conferido de novo
    public void Todo_modelo_baixado_tem_conferencia_e_endereco_fixo() =>
        Assert.All(ErinomeVoice.Files.Concat(LightEar.Files).Concat(Parakeet.Files).Concat(WorldEar.Files).Concat(WorldVoice.Files).Append(SextaFeira.Infrastructure.Engines.ModelFile.EmbeddingGemma), f =>
        {
            Assert.Matches("^[0-9a-f]{64}$", f.Sha256);
            Assert.Matches("^https://huggingface\\.co/[^/]+/[^/]+/resolve/[0-9a-f]{40}/", f.Url);
        });

    public void Dispose()
    {
        DataPaths.Initialize(_before);
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { } // uma conversa ainda pode estar sendo gravada
    }
}
