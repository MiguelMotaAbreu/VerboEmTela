namespace VerboEmTela.Speech.SherpaOnnx;

public sealed class LocalVoiceCatalog
{
    private readonly Dictionary<string, string> _directories = new(StringComparer.OrdinalIgnoreCase);

    public LocalVoiceCatalog(string defaultVoiceDirectory, string? configurationPath)
    {
        DefaultDirectory = Path.GetFullPath(defaultVoiceDirectory);
        if (configurationPath is null)
        {
            return;
        }

        var directory = Path.GetDirectoryName(Path.GetFullPath(configurationPath.Trim()))!;
        var voicesDirectory = Path.Combine(directory, "vozes");
        if (!Directory.Exists(voicesDirectory))
        {
            return;
        }

        foreach (var voiceDirectory in Directory.EnumerateDirectories(voicesDirectory).Order(StringComparer.Ordinal))
        {
            var id = Path.GetFileName(voiceDirectory);
            if (id.StartsWith("pt_BR-", StringComparison.Ordinal) && id.Length > "pt_BR-".Length &&
                id.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_') &&
                !string.Equals(id, PiperSpeechEngine.DefaultVoiceId, StringComparison.OrdinalIgnoreCase) &&
                HasVoiceFiles(voiceDirectory, id))
            {
                _directories.TryAdd(id, voiceDirectory);
            }
        }
    }

    private string DefaultDirectory { get; }

    public IReadOnlyList<string> VoiceIds => [PiperSpeechEngine.DefaultVoiceId, .. _directories.Keys];

    public PiperSpeechEngine Open(string? voiceId)
    {
        var voice = Resolve(voiceId);
        return new PiperSpeechEngine(voice.Directory, voice.Id);
    }

    public void EnsureAvailable(string? voiceId) => _ = Resolve(voiceId);

    private (string Directory, string Id) Resolve(string? voiceId)
    {
        var isDefault = voiceId is null || string.Equals(voiceId, PiperSpeechEngine.DefaultVoiceId, StringComparison.OrdinalIgnoreCase);
        var directory = isDefault ? DefaultDirectory : _directories.GetValueOrDefault(voiceId!);
        var id = isDefault ? PiperSpeechEngine.DefaultVoiceId : Path.GetFileName(directory);
        if (directory is null || id is null || !HasVoiceFiles(directory, id))
        {
            throw new FileNotFoundException("A voz selecionada não está disponível. Confira a pasta vozes ou selecione a voz Faber.");
        }

        return (directory, id);
    }

    private static bool HasVoiceFiles(string directory, string id) =>
        File.Exists(Path.Combine(directory, $"{id}.onnx")) &&
        File.Exists(Path.Combine(directory, "tokens.txt")) &&
        File.Exists(Path.Combine(directory, "espeak-ng-data", "phontab"));
}
