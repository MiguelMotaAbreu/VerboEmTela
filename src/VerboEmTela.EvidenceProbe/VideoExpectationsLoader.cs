using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using VerboEmTela.Core.Detection;
using VerboEmTela.Core.Ocr;
using VerboEmTela.Windows.Configuration;

namespace VerboEmTela.EvidenceProbe;

internal sealed record VideoExpectations
{
    public required int SchemaVersion { get; init; }
    public required string VideoSha256 { get; init; }
    public required ExpectedVideoOccurrence[] Occurrences { get; init; }
}

internal sealed record ExpectedVideoOccurrence
{
    public required int StartMilliseconds { get; init; }
    public required int EndMilliseconds { get; init; }
    public required IdentityKind IdentityKind { get; init; }
    public required string Identity { get; init; }
    public required string Destination { get; init; }
}

internal static class VideoExpectationsLoader
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        AllowDuplicateProperties = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter<IdentityKind>(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
    };

    public static async Task<VideoExpectations> LoadAsync(
        string videoPath, string expectationsPath, CancellationToken cancellationToken = default)
    {
        using var video = OpenVideo(videoPath);
        return await LoadAsync(video, expectationsPath, cancellationToken);
    }

    public static FileStream OpenVideo(string videoPath)
    {
        try
        {
            return File.OpenRead(videoPath);
        }
        catch (Exception error) when (IsFileAccessError(error))
        {
            throw new ConfigurationException("Não foi possível abrir o vídeo para verificar seu SHA-256.");
        }
    }

    public static async Task<VideoExpectations> LoadAsync(
        Stream video, string expectationsPath, CancellationToken cancellationToken = default)
    {
        VideoExpectations? expectations;
        try
        {
            await using var file = File.OpenRead(expectationsPath);
            expectations = await JsonSerializer.DeserializeAsync<VideoExpectations>(file, SerializerOptions, cancellationToken);
        }
        catch (JsonException)
        {
            throw new ConfigurationException("O JSON não corresponde ao formato esperado para a referência de chamadas.");
        }
        catch (Exception error) when (IsFileAccessError(error))
        {
            throw new ConfigurationException("Não foi possível ler o arquivo de referência.");
        }

        if (expectations is not { SchemaVersion: 1 })
        {
            throw new ConfigurationException("A referência deve ser um objeto JSON com schemaVersion igual a 1.");
        }

        if (expectations.VideoSha256.Length != 64 || !expectations.VideoSha256.All(Uri.IsHexDigit))
        {
            throw new ConfigurationException("O campo videoSha256 deve conter os 64 dígitos hexadecimais do SHA-256.");
        }

        ValidateOccurrences(expectations.Occurrences);

        string hash;
        try
        {
            hash = Convert.ToHexString(await SHA256.HashDataAsync(video, cancellationToken));
        }
        catch (Exception error) when (IsFileAccessError(error))
        {
            throw new ConfigurationException("Não foi possível ler o vídeo para verificar seu SHA-256.");
        }

        if (!string.Equals(expectations.VideoSha256, hash, StringComparison.OrdinalIgnoreCase))
        {
            throw new ConfigurationException("O SHA-256 da referência não corresponde ao vídeo informado.");
        }

        return expectations;
    }

    private static void ValidateOccurrences(ExpectedVideoOccurrence[] occurrences)
    {
        var previousEnd = 0;
        for (var index = 0; index < occurrences.Length; index++)
        {
            var occurrence = occurrences[index];
            if (occurrence is null || occurrence.StartMilliseconds < previousEnd || occurrence.EndMilliseconds <= occurrence.StartMilliseconds)
            {
                throw new ConfigurationException($"A ocorrência {index + 1} deve ter uma janela positiva, em ordem e sem sobreposição.");
            }

            var field = occurrence.IdentityKind is IdentityKind.Name ? OcrFieldKind.Name : OcrFieldKind.Password;
            var identity = OcrTextNormalizer.Normalize(field, new OcrRegionRead(occurrence.Identity)).Text;
            var destination = OcrTextNormalizer.Normalize(OcrFieldKind.Destination, new OcrRegionRead(occurrence.Destination)).Text;
            if (identity is null || destination is null)
            {
                throw new ConfigurationException($"A ocorrência {index + 1} exige uma identificação e um destino válidos.");
            }

            occurrences[index] = occurrence with { Identity = identity, Destination = destination };
            previousEnd = occurrence.EndMilliseconds;
        }
    }

    private static bool IsFileAccessError(Exception error) =>
        error is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException;
}
