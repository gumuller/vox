namespace Transcriber.Models;

public sealed record ResolvedModel(string DisplayName, string FilePath, bool EnglishOnly, bool WasDownloaded);

public sealed class ModelManager
{
    private static readonly HttpClient Http = CreateHttpClient();

    public string ModelsDirectory { get; }

    public ModelManager(string? overrideDirectory = null)
    {
        ModelsDirectory = ResolveModelsDirectory(overrideDirectory);
    }

    public static string ResolveModelsDirectory(string? overrideDirectory = null)
    {
        if (!string.IsNullOrWhiteSpace(overrideDirectory))
            return Path.GetFullPath(overrideDirectory);

        var envDir = Environment.GetEnvironmentVariable("TRANSCRIBER_MODELS_DIR");
        if (!string.IsNullOrWhiteSpace(envDir))
            return Path.GetFullPath(envDir);

        // Support portable mode: if a "models" folder already exists beside the executable, use it.
        var exeDir = Path.GetDirectoryName(Environment.ProcessPath);
        if (!string.IsNullOrWhiteSpace(exeDir))
        {
            var portableDir = Path.Combine(exeDir, "models");
            if (Directory.Exists(portableDir))
                return portableDir;
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "transcriber", "models");
    }

    public string GetModelPath(WhisperModelInfo model) =>
        Path.Combine(ModelsDirectory, model.FileName);

    public bool IsInstalled(WhisperModelInfo model)
    {
        var path = GetModelPath(model);
        return File.Exists(path) && new FileInfo(path).Length > 1024 * 1024;
    }

    public long? GetInstalledSize(WhisperModelInfo model)
    {
        var path = GetModelPath(model);
        return File.Exists(path) ? new FileInfo(path).Length : null;
    }

    public bool RemoveModel(string nameOrFileName, out string? removedPath)
    {
        removedPath = null;
        var model = ModelCatalog.Find(nameOrFileName);
        if (model is null)
            return false;

        var path = GetModelPath(model);
        if (!File.Exists(path))
            return false;

        File.Delete(path);
        removedPath = path;
        return true;
    }

    public async Task<ResolvedModel> EnsureModelAsync(
        string modelSpec,
        Action<long, long?>? onProgress = null,
        CancellationToken cancellationToken = default)
    {
        // Direct file path (100% offline / custom GGML model)
        if (File.Exists(modelSpec))
        {
            var fullPath = Path.GetFullPath(modelSpec);
            var fileName = Path.GetFileName(fullPath);
            var englishOnly = fileName.Contains(".en", StringComparison.OrdinalIgnoreCase);
            return new ResolvedModel(Path.GetFileNameWithoutExtension(fullPath), fullPath, englishOnly, false);
        }

        var info = ModelCatalog.Find(modelSpec)
            ?? throw new ArgumentException(
                $"Unknown model '{modelSpec}'. Run 'transcribe models' to see available models or pass a path to a local .bin file.");

        var targetPath = GetModelPath(info);
        if (IsInstalled(info))
            return new ResolvedModel(info.Name, targetPath, info.EnglishOnly, false);

        await DownloadModelAsync(info, onProgress, cancellationToken);
        return new ResolvedModel(info.Name, targetPath, info.EnglishOnly, true);
    }

    public async Task<string> DownloadModelAsync(
        WhisperModelInfo model,
        Action<long, long?>? onProgress = null,
        CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(ModelsDirectory);
        var finalPath = GetModelPath(model);
        var tempPath = finalPath + ".part";

        try
        {
            using var response = await Http.GetAsync(
                model.DownloadUrl,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);
            response.EnsureSuccessStatusCode();

            var totalBytes = response.Content.Headers.ContentLength ?? model.ApproximateBytes;
            await using var networkStream = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using (var fileStream = new FileStream(
                tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                long downloaded = 0;
                int read;
                while ((read = await networkStream.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    await fileStream.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    downloaded += read;
                    onProgress?.Invoke(downloaded, totalBytes);
                }
            }

            File.Move(tempPath, finalPath, overwrite: true);
            return finalPath;
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Ignore cleanup failures
        }
    }

    private static HttpClient CreateHttpClient()
    {
        var handler = new HttpClientHandler { AllowAutoRedirect = true };
        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromMinutes(30)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("VoxTranscriber/1.0");
        return client;
    }
}
