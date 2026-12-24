using Xunit;
using Microsoft.Extensions.Logging.Abstractions;
using SextaFeira.Infrastructure.Storage;

namespace SextaFeira.Tests;

[Collection("dados")]
public sealed class SecretTests : IDisposable
{
    private const string Key = "chave-inventada-para-teste-123";
    private readonly string _folder = Directory.CreateTempSubdirectory("sexta-cifra-").FullName;
    public void Dispose() => Directory.Delete(_folder, true);

    [Fact]
    public void Cifra_abre_so_com_a_senha_daqui()
    {
        var box = FileSecretBox.In(_folder);
        var hidden = box.Seal(Key);
        Assert.DoesNotContain(Key, hidden);
        Assert.NotEqual(hidden, box.Seal(Key));
        Assert.Equal(hidden, box.Seal(hidden)); // não cifra duas vezes
        Assert.Equal(Key, FileSecretBox.In(_folder).Open(hidden));
        Assert.Equal("aberta", box.Open("aberta"));
        Assert.Equal("", box.Seal(""));
        Assert.Null(FileSecretBox.In(Directory.CreateDirectory(Path.Combine(_folder, "outra")).FullName).Open(hidden));
        Assert.Null(box.Open("cifrado:%%%"));
        Assert.Null(box.Open(hidden[..^2] + (hidden.EndsWith("AA") ? "BB" : "AA")));
    }

    [Fact]
    public async Task Configuracoes_guardam_a_chave_cifrada_e_cifram_a_que_estava_aberta()
    {
        var before = DataPaths.Root;
        DataPaths.Initialize(_folder);
        try
        {
            File.WriteAllText(DataPaths.Settings, "{\"UserName\":\"Ana\",\"Gemini\":{\"ApiKey\":\"" + Key + "\"}}");
            var old = new JsonSettingsStore(NullLogger<JsonSettingsStore>.Instance);
            Assert.Equal(Key, old.Current.Gemini.ApiKey);
            Assert.DoesNotContain(Key, File.ReadAllText(DataPaths.Settings));

            var next = JsonSettingsStore.Clone(old.Current);
            next.Groq.ApiKey = Key + "-groq";
            await old.SaveAsync(next);
            Assert.DoesNotContain(Key, File.ReadAllText(DataPaths.Settings));
            Assert.Equal(Key + "-groq", old.Current.Groq.ApiKey); // na memória continua valendo

            var again = new JsonSettingsStore(NullLogger<JsonSettingsStore>.Instance).Current;
            Assert.Equal((Key, Key + "-groq", "Ana"), (again.Gemini.ApiKey, again.Groq.ApiKey, again.UserName));

            File.Delete(Path.Combine(_folder, FileSecretBox.FileName)); // sem a senha, perde a chave e mantém o resto
            var lost = new JsonSettingsStore(NullLogger<JsonSettingsStore>.Instance).Current;
            Assert.Equal(("", "Ana"), (lost.Gemini.ApiKey, lost.UserName));
        }
        finally { DataPaths.Initialize(before); }
    }

    [Fact]
    public void Senha_da_cifra_so_o_dono_le()
    {
        FileSecretBox.In(_folder).Seal(Key);
        var file = Path.Combine(_folder, FileSecretBox.FileName);
        Assert.Equal(32, new FileInfo(file).Length);
        if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
    }
}
