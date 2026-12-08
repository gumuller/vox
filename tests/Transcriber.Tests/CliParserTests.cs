using Transcriber.Cli;
using Transcriber.Models;
using Transcriber.Output;
using Xunit;

namespace Transcriber.Tests;

public sealed class CliParserTests
{
    [Fact]
    public void NoArgs_ShowsHelp()
    {
        var opts = CliParser.Parse([]);
        Assert.Equal(CommandKind.Help, opts.Command);
    }

    [Fact]
    public void DirectFileArgs_ParseFilesAndFlags()
    {
        var opts = CliParser.Parse(["a.mp3", "b.wav", "-m", "small.en-q5", "-f", "srt", "-o", "out.srt", "-c", "-t", "6", "-q"]);

        Assert.Equal(CommandKind.TranscribeFiles, opts.Command);
        Assert.Equal(["a.mp3", "b.wav"], opts.InputFiles);
        Assert.Equal("small.en-q5", opts.Model);
        Assert.Equal(OutputFormat.Srt, opts.Format);
        Assert.Equal("out.srt", opts.OutputPath);
        Assert.True(opts.CopyToClipboard);
        Assert.Equal(6, opts.Threads);
        Assert.True(opts.Quiet);
    }

    [Fact]
    public void MicCommand_ParsesLoopbackDeviceAndVadSettings()
    {
        var opts = CliParser.Parse(["mic", "--loopback", "-d", "2", "--vad-threshold", "0.025", "--silence-ms", "900", "--max-chunk-sec", "15"]);

        Assert.Equal(CommandKind.LiveMic, opts.Command);
        Assert.True(opts.Loopback);
        Assert.Equal(2, opts.DeviceIndex);
        Assert.Equal(0.025f, opts.VadThreshold, precision: 4);
        Assert.Equal(900, opts.SilenceMs);
        Assert.Equal(15, opts.MaxChunkSeconds);
    }

    [Fact]
    public void ModelsSubcommand_ParsesDownloadActionAndTarget()
    {
        var opts = CliParser.Parse(["models", "download", "large-v3-turbo-q5"]);

        Assert.Equal(CommandKind.Models, opts.Command);
        Assert.Equal("download", opts.ModelsAction);
        Assert.Equal("large-v3-turbo-q5", opts.ModelsTarget);
    }

    [Theory]
    [InlineData("--unknown-flag")]
    [InlineData("-f", "invalid")]
    [InlineData("-t", "0")]
    [InlineData("-d", "-1")]
    public void InvalidArgs_ThrowArgumentException(params string[] args)
    {
        Assert.Throws<ArgumentException>(() => CliParser.Parse(args));
    }

    [Fact]
    public void ModelCatalog_ResolvesDefaultAndFileNames()
    {
        var def = ModelCatalog.Find(ModelCatalog.DefaultModelName);
        Assert.NotNull(def);
        Assert.True(def.EnglishOnly);

        var byFile = ModelCatalog.Find("ggml-large-v3-turbo-q5_0.bin");
        Assert.NotNull(byFile);
        Assert.Equal("large-v3-turbo-q5", byFile.Name);
    }
}
