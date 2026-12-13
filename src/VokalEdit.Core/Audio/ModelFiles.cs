using System.Net.Http;

namespace VokalEdit.Core.Audio;

public sealed record ModelFile(
    string Key,
    string DisplayName,
    string RelativePath,
    long ExpectedBytes,
    string DownloadUrl,
    string License,
    string LicenseUrl)
{
    public string SizeText => ExpectedBytes >= 1_000_000
        ? $"{ExpectedBytes / 1_000_000.0:0.#} MB"
        : $"{ExpectedBytes / 1_000.0:0.#} KB";
}

public static class ModelFiles
{
    public const string FolderName = "models";

    public static ModelFile Crepe { get; } = new(
        "crepe",
        "CREPE full pitch model",
        "crepe/crepe_onnx_full.onnx",
        88_984_790,
        "https://huggingface.co/UAI-Software/crepe-onnx/resolve/main/crepe_onnx_full.onnx?download=true",
        "MIT",
        "https://github.com/marl/crepe/blob/master/LICENSE");

    public static ModelFile BasicPitch { get; } = new(
        "basic-pitch",
        "Spotify Basic Pitch note model",
        "basic-pitch/nmp.onnx",
        230_444,
        "https://huggingface.co/AEmotionStudio/basic-pitch-onnx-models/resolve/main/nmp.onnx?download=true",
        "Apache-2.0",
        "https://github.com/spotify/basic-pitch/blob/main/LICENSE");

    public static IReadOnlyList<ModelFile> All { get; } = new[] { Crepe, BasicPitch };

    public static string ModelsDirectory(string? overrideDirectory = null) =>
        overrideDirectory ?? Path.Combine(AppContext.BaseDirectory, FolderName);

    public static string PathFor(ModelFile model, string? overrideDirectory = null) =>
        Path.Combine(ModelsDirectory(overrideDirectory), model.RelativePath.Replace('/', Path.DirectorySeparatorChar));

    public static bool Exists(ModelFile model, string? overrideDirectory = null) =>
        File.Exists(PathFor(model, overrideDirectory));

    public static string CreditsText =>
        "CREPE pitch model: MIT licence, https://github.com/marl/crepe\n" +
        "CREPE ONNX export: https://huggingface.co/UAI-Software/crepe-onnx (MIT)\n" +
        "Spotify Basic Pitch: Apache-2.0, https://github.com/spotify/basic-pitch\n" +
        "ONNX Runtime and DirectML: MIT, https://github.com/microsoft/onnxruntime\n" +
        "NAudio: MIT, https://github.com/naudio/NAudio";
}

public sealed class ModelMissingException : FileNotFoundException
{
    public ModelMissingException(ModelFile model, string path)
        : base($"{model.DisplayName} is missing. Expected it at {path}.", path)
    {
        Model = model;
    }

    public ModelFile Model { get; }
}

/// <summary>Downloads a model only when the user presses the download button.</summary>
public static class ModelDownloader
{
    private static readonly HttpClient Client = new()
    {
        Timeout = TimeSpan.FromMinutes(20)
    };

    public static async Task DownloadAsync(
        ModelFile model,
        string destination,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        string? directory = Path.GetDirectoryName(destination);
        if (string.IsNullOrEmpty(directory))
        {
            throw new ArgumentException("The model path has no folder.", nameof(destination));
        }

        Directory.CreateDirectory(directory);
        string temporary = destination + ".download";

        try
        {
            using var response = await Client.GetAsync(
                model.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();
            long? total = response.Content.Headers.ContentLength;

            await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken))
            await using (var target = File.Create(temporary))
            {
                var buffer = new byte[81920];
                long readTotal = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    readTotal += read;
                    if (total is > 0)
                    {
                        progress?.Report(readTotal / (double)total.Value);
                    }
                }
            }

            var info = new FileInfo(temporary);
            if (info.Length < 1024 || info.Length < model.ExpectedBytes / 2)
            {
                throw new InvalidDataException(
                    $"The downloaded {model.DisplayName} file is too small. Try again later.");
            }

            File.Move(temporary, destination, overwrite: true);
            progress?.Report(1);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }
}
