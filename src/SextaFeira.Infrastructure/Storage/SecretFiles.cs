namespace SextaFeira.Infrastructure.Storage;

/// <summary>Arquivos com acessos às contas da pessoa: cifrados inteiros, e só o dono do processo lê.</summary>
public sealed class SecretFiles(ISecretBox? box = null)
{
    private static readonly object Lock = new();
    private readonly ISecretBox _box = box ?? FileSecretBox.In(DataPaths.Root);

    /// <summary>Nulo se não existe, ou se foi cifrado em outra instalação. O que ainda estava em texto comum é cifrado agora.</summary>
    public string? Read(string path)
    {
        lock (Lock)
        {
            if (!File.Exists(path)) return null;
            var text = File.ReadAllText(path);
            if (text.Length == 0) return null;
            if (!SecretText.IsSealed(text)) { Write(path, text); return text; }
            return _box.Open(text);
        }
    }

    public void Write(string path, string text)
    {
        lock (Lock)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp"; // nunca fica pela metade
            File.Delete(temp);
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var writer = new StreamWriter(temp, options)) writer.Write(_box.Seal(text));
            File.Move(temp, path, true);
        }
    }
}
