namespace ChessArena.Tests;

using ChessArena.Infrastructure;
using Xunit;

public class PastedBotBuilderTests
{
    [Theory]
    [InlineData("python", "python")]
    [InlineData("PY", "python")]
    [InlineData("cpp", "cpp")]
    [InlineData("C++", "cpp")]
    [InlineData("csharp", "csharp")]
    [InlineData("C#", "csharp")]
    [InlineData("javascript", "javascript")]
    [InlineData("Node", "javascript")]
    [InlineData("go", "go")]
    [InlineData("Golang", "go")]
    public void NormalizeLanguage_AcceptsAliases(string input, string expected)
    {
        Assert.Equal(expected, PastedBotBuilder.NormalizeLanguage(input));
    }

    [Fact]
    public void NormalizeLanguage_UnknownLanguageThrows()
    {
        Assert.Throws<ArgumentException>(() => PastedBotBuilder.NormalizeLanguage("rust"));
        Assert.Throws<ArgumentException>(() => PastedBotBuilder.NormalizeLanguage(null));
        Assert.Throws<ArgumentException>(() => PastedBotBuilder.NormalizeLanguage("  "));
    }

    [Theory]
    [InlineData("python", "main.py", "python3")]
    [InlineData("cpp", "main.cpp", "g++")]
    [InlineData("csharp", "Program.cs", "dotnet publish")]
    [InlineData("javascript", "main.js", "node")]
    [InlineData("go", "main.go", "go build")]
    public void Templates_MapLanguageToSourceFileAndCommand(
        string language,
        string fileName,
        string commandFragment
    )
    {
        Assert.Equal(fileName, PastedBotBuilder.GetSourceFileName(language));
        Assert.Contains(commandFragment, PastedBotBuilder.GetDockerfile(language));
    }

    [Fact]
    public async Task BuildAsync_RejectsEmptySourceBeforeDockerRuns()
    {
        await Assert.ThrowsAsync<ArgumentException>(
            () => PastedBotBuilder.BuildAsync("python", "   ")
        );
        await Assert.ThrowsAsync<ArgumentException>(
            () => PastedBotBuilder.BuildAsync("python", null)
        );
    }

    [Fact]
    public async Task BuildAsync_RejectsUnknownLanguageAndOversizeSource()
    {
        await Assert.ThrowsAsync<ArgumentException>(
            () => PastedBotBuilder.BuildAsync("rust", "fn main() {}")
        );
        string huge = new('x', PastedBotBuilder.MaxSourceChars + 1);
        await Assert.ThrowsAsync<ArgumentException>(
            () => PastedBotBuilder.BuildAsync("python", huge)
        );
    }
}
