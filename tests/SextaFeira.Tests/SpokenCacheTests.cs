using SextaFeira.Infrastructure.Voice;
using Xunit;

namespace SextaFeira.Tests;

public class SpokenCacheTests
{
    [Fact]
    public void Devolve_o_mesmo_audio_e_tira_a_frase_usada_ha_mais_tempo()
    {
        var cache = new SpokenCache(max: 2);
        cache.Keep("Sim?", [[1], [2]]);
        cache.Keep("Vou pesquisar.", [[3]]);
        Assert.Equal([[1], [2]], cache.Get("Sim?")!);
        cache.Keep("Pode falar.", [[4]]);
        Assert.Null(cache.Get("Vou pesquisar."));
        Assert.NotNull(cache.Get("Sim?"));
    }

    [Fact]
    public void Frase_longa_nao_ocupa_memoria()
    {
        var cache = new SpokenCache();
        var text = new string('a', 100);
        cache.Keep(text, [[1]]);
        Assert.Null(cache.Get(text));
    }
}
