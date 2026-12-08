namespace Transcriber.Models;

public sealed record WhisperModelInfo(
    string Name,
    string FileName,
    long ApproximateBytes,
    bool EnglishOnly,
    string SpeedTier,
    string QualityTier,
    string Description)
{
    public string DownloadUrl =>
        $"https://huggingface.co/ggerganov/whisper.cpp/resolve/main/{FileName}";

    public string HumanSize => FormatBytes(ApproximateBytes);

    public static string FormatBytes(long bytes) => bytes switch
    {
        >= 1_000_000_000 => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{bytes / 1_000_000_000.0:0.00} GB"),
        >= 1_000_000 => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{bytes / 1_000_000.0:0.0} MB"),
        >= 1_000 => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{bytes / 1_000.0:0.0} KB"),
        _ => $"{bytes} B"
    };
}

public static class ModelCatalog
{
    public const string DefaultModelName = "base.en-q5";

    private static readonly WhisperModelInfo[] AllModels =
    [
        new("tiny.en-q5",         "ggml-tiny.en-q5_1.bin",         32_200_000,    true,  "⚡⚡⚡ Ultra", "Basic",     "Fastest quantized English model"),
        new("tiny.en",            "ggml-tiny.en.bin",              77_700_000,    true,  "⚡⚡⚡ Ultra", "Basic+",    "Full-precision tiny English model"),
        new("tiny-q5",            "ggml-tiny-q5_1.bin",            32_200_000,    false, "⚡⚡⚡ Ultra", "Basic",     "Fastest quantized multilingual model"),
        new("tiny",               "ggml-tiny.bin",                 77_700_000,    false, "⚡⚡⚡ Ultra", "Basic+",    "Full-precision tiny multilingual model"),
        new("base.en-q5",         "ggml-base.en-q5_1.bin",         59_700_000,    true,  "⚡⚡ Fast",   "Good",      "Recommended default — fast & crisp English"),
        new("base.en",            "ggml-base.en.bin",              147_900_000,   true,  "⚡⚡ Fast",   "Good+",     "Full-precision base English model"),
        new("base-q5",            "ggml-base-q5_1.bin",            59_700_000,    false, "⚡⚡ Fast",   "Good",      "Fast quantized multilingual model"),
        new("base",               "ggml-base.bin",                 147_900_000,   false, "⚡⚡ Fast",   "Good+",     "Full-precision base multilingual model"),
        new("small.en-q5",        "ggml-small.en-q5_1.bin",        190_100_000,   true,  "⚡ Balanced", "Great",     "Sweet spot for English accuracy & speed"),
        new("small.en",           "ggml-small.en.bin",             487_600_000,   true,  "⚡ Balanced", "Great+",    "Full-precision small English model"),
        new("small-q5",           "ggml-small-q5_1.bin",           190_100_000,   false, "⚡ Balanced", "Great",     "Balanced quantized multilingual model"),
        new("small",              "ggml-small.bin",                487_600_000,   false, "⚡ Balanced", "Great+",    "Full-precision small multilingual model"),
        new("medium.en-q5",       "ggml-medium.en-q5_0.bin",       539_200_000,   true,  "● Moderate",  "High",      "High-accuracy quantized English model"),
        new("medium.en",          "ggml-medium.en.bin",            1_533_800_000, true,  "● Moderate",  "High+",     "Full-precision medium English model"),
        new("medium-q5",          "ggml-medium-q5_0.bin",          539_200_000,   false, "● Moderate",  "High",      "High-accuracy quantized multilingual model"),
        new("large-v3-turbo-q5",  "ggml-large-v3-turbo-q5_0.bin",  574_000_000,   false, "⚡ Fast-Pro", "Best",      "State-of-the-art fast quantized multilingual"),
        new("large-v3-turbo",     "ggml-large-v3-turbo.bin",       1_624_500_000, false, "● Moderate",  "Best+",     "State-of-the-art full-precision multilingual"),
    ];

    public static IReadOnlyList<WhisperModelInfo> Models => AllModels;

    public static WhisperModelInfo? Find(string nameOrFileName)
    {
        if (string.IsNullOrWhiteSpace(nameOrFileName))
            return null;

        var key = nameOrFileName.Trim();
        return AllModels.FirstOrDefault(m =>
            m.Name.Equals(key, StringComparison.OrdinalIgnoreCase) ||
            m.FileName.Equals(key, StringComparison.OrdinalIgnoreCase));
    }
}
