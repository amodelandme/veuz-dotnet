using Veuz.Server.Hosting;

namespace Veuz.Server.Tests;

public sealed class CliArgsTests
{
    [Fact]
    public void Parses_positional_path_and_flags()
    {
        var result = CliArgs.Parse(["./my-repo", "--port", "5199", "--no-open"]);

        Assert.Null(result.Error);
        Assert.False(result.ShowHelp);
        Assert.Equal(Path.GetFullPath("./my-repo"), result.Settings["Veuz:TargetPath"]);
        Assert.Equal("5199", result.Settings["Veuz:Port"]);
        Assert.Equal("false", result.Settings["Veuz:OpenBrowser"]);
        Assert.Empty(result.RemainingArgs);
    }

    [Fact]
    public void Supports_equals_syntax_for_port()
    {
        var result = CliArgs.Parse(["--port=5201"]);

        Assert.Null(result.Error);
        Assert.Equal("5201", result.Settings["Veuz:Port"]);
    }

    [Fact]
    public void Reports_help_flag()
    {
        var result = CliArgs.Parse(["--help"]);

        Assert.True(result.ShowHelp);
        Assert.Null(result.Error);
    }

    [Theory]
    [InlineData("--port")]
    [InlineData("--port=not-a-number")]
    [InlineData("--port=70000")]
    public void Rejects_missing_or_invalid_port(string arg)
    {
        var result = CliArgs.Parse([arg]);

        Assert.NotNull(result.Error);
    }
}
