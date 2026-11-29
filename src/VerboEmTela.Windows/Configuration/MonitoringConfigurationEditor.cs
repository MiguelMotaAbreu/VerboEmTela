using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace VerboEmTela.Windows.Configuration;

public sealed class MonitoringConfigurationEditor
{
    public void SaveAudioSettings(string path, int volumePercent, decimal speed, string? voiceId = null) =>
        Update(path, (document, _) =>
        {
            SetValue(document, "announcementVolumePercent", JsonValue.Create(volumePercent));
            SetValue(document, "announcementSpeed", JsonValue.Create(speed));
            if (voiceId is not null)
            {
                SetValue(document, "announcementVoiceId", JsonValue.Create(voiceId));
            }
        });

    public void SaveDestinationPronunciations(
        string path,
        IReadOnlyDictionary<string, string>? originalMappings,
        IReadOnlyList<KeyValuePair<string, string>> entries) =>
        Update(path, (document, configuration) =>
        {
            var current = configuration.DestinationPronunciations;
            var unchanged = originalMappings is null ? current is null :
                current is not null && originalMappings.Count == current.Count &&
                originalMappings.All(pair => current.TryGetValue(pair.Key, out var value) && value == pair.Value);
            if (!unchanged)
            {
                throw new ConfigurationException("Os destinos foram alterados no arquivo. Reabra o editor para carregar a versão atual.");
            }

            var mappings = new JsonObject();
            foreach (var (destination, pronunciation) in entries)
            {
                if (!mappings.TryAdd(destination, JsonValue.Create(pronunciation)))
                {
                    throw new ConfigurationException("Cada destino deve aparecer uma única vez.");
                }
            }

            SetValue(document, "destinationPronunciations", mappings);
        });

    private static void Update(string path, Action<JsonObject, MonitoringConfiguration> edit)
    {
        try
        {
            var fullPath = Path.GetFullPath(path.Trim());
            using var file = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var reader = new StreamReader(file);
            var original = reader.ReadToEnd();
            var loader = new MonitoringConfigurationLoader();
            var configuration = loader.Parse(original);

            var document = JsonNode.Parse(original)!.AsObject();
            edit(document, configuration);
            var updated = document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine;
            _ = loader.Parse(updated);

            var stagedPath = Path.Combine(Path.GetDirectoryName(fullPath)!, $".verboemtela-{Guid.NewGuid():N}.tmp");
            try
            {
                File.WriteAllText(stagedPath, updated);
                if (!string.Equals(File.ReadAllText(fullPath), original, StringComparison.Ordinal))
                {
                    throw new ConfigurationException("A configuração mudou durante a gravação. Confira o arquivo e tente novamente.");
                }

                File.Replace(stagedPath, fullPath, destinationBackupFileName: null);
            }
            finally
            {
                File.Delete(stagedPath);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new ConfigurationException("Não foi possível salvar os ajustes no arquivo de configuração.", error);
        }
    }

    private static void SetValue(JsonObject document, string name, JsonNode value)
    {
        var previousNames = document.Select(property => property.Key)
            .Where(key => string.Equals(key, name, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        foreach (var previousName in previousNames)
        {
            document.Remove(previousName);
        }

        document[name] = value;
    }
}
