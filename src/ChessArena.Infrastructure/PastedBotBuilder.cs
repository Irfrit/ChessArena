namespace ChessArena.Infrastructure;

using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Logging;

// Packages user-pasted bot source into a local Docker image that speaks UCI over stdio.
public static class PastedBotBuilder
{
    public const int MaxSourceChars = 200_000;

    public sealed record BuiltBotImage(string Tag, string LogTail);

    public static string NormalizeLanguage(string? language) =>
        (language ?? "").Trim().ToLowerInvariant() switch
        {
            "python" or "py" => "python",
            "cpp" or "c++" or "cc" => "cpp",
            "csharp" or "c#" or "cs" => "csharp",
            "javascript" or "js" or "node" => "javascript",
            "go" or "golang" => "go",
            _ => throw new ArgumentException(
                $"Unsupported bot language '{language}'. Use python, cpp, csharp, javascript or go."
            ),
        };

    private static (string FileName, string Dockerfile) TemplateFor(string language) =>
        language switch
        {
            "python" => (
                "main.py",
                "FROM python:3.12-slim\nWORKDIR /app\nCOPY main.py .\nCMD [\"python3\", \"-u\", \"main.py\"]\n"
            ),
            "cpp" => (
                "main.cpp",
                "FROM gcc:13-bookworm\nWORKDIR /src\nCOPY main.cpp .\nRUN g++ -O3 -std=c++17 -o /bot main.cpp\nCMD [\"/bot\"]\n"
            ),
            "csharp" => (
                "Program.cs",
                "FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build\nWORKDIR /src\nCOPY Program.cs .\nCOPY bot.csproj .\nRUN dotnet publish -c Release -o /out\nFROM mcr.microsoft.com/dotnet/runtime:9.0\nWORKDIR /app\nCOPY --from=build /out .\nCMD [\"dotnet\", \"bot.dll\"]\n"
            ),
            "javascript" => (
                "main.js",
                "FROM node:20-slim\nWORKDIR /app\nCOPY main.js .\nCMD [\"node\", \"main.js\"]\n"
            ),
            "go" => (
                "main.go",
                "FROM golang:1.23-alpine\nWORKDIR /src\nCOPY main.go .\nRUN go mod init bot && go build -o /bot .\nCMD [\"/bot\"]\n"
            ),
            _ => throw new ArgumentException($"Unsupported bot language '{language}'."),
        };

    public static string GetSourceFileName(string language) =>
        TemplateFor(NormalizeLanguage(language)).FileName;

    public static string GetDockerfile(string language) =>
        TemplateFor(NormalizeLanguage(language)).Dockerfile;

    private const string CSharpProject =
        "<Project Sdk=\"Microsoft.NET.Sdk\">\n<PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net9.0</TargetFramework><AssemblyName>bot</AssemblyName></PropertyGroup>\n</Project>\n";

    public static async Task<BuiltBotImage> BuildAsync(
        string? language,
        string? sourceCode,
        CancellationToken ct = default,
        ILogger? logger = null
    )
    {
        string lang = NormalizeLanguage(language);
        if (string.IsNullOrWhiteSpace(sourceCode))
            throw new ArgumentException("Bot source code is required.");
        if (sourceCode.Length > MaxSourceChars)
            throw new ArgumentException($"Bot source is too large (max {MaxSourceChars} chars).");

        var (fileName, dockerfile) = TemplateFor(lang);
        string tag = $"chessarena-bot-{Guid.NewGuid():N}:latest";
        string dir = Path.Combine(
            Path.GetTempPath(),
            "chessarena-bot-builds",
            Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(dir);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(dir, fileName), sourceCode, ct);
            await File.WriteAllTextAsync(Path.Combine(dir, "Dockerfile"), dockerfile, ct);
            if (lang == "csharp")
                await File.WriteAllTextAsync(Path.Combine(dir, "bot.csproj"), CSharpProject, ct);

            var psi = new ProcessStartInfo("docker")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            // ArgumentList skips shell parsing so user input cannot inject shell commands.
            foreach (string arg in new[] { "build", "-t", tag, dir })
                psi.ArgumentList.Add(arg);

            using var buildCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            buildCts.CancelAfter(TimeSpan.FromSeconds(180));
            using var process =
                Process.Start(psi)
                ?? throw new InvalidOperationException("Failed to start docker build.");

            var stderrTask = process.StandardError.ReadToEndAsync(buildCts.Token);
            var stdoutTask = process.StandardOutput.ReadToEndAsync(buildCts.Token);
            try
            {
                await process.WaitForExitAsync(buildCts.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
                {
                    logger?.LogDebug(ex, "Docker build process already exited before Kill.");
                }
                throw new ArgumentException(
                    $"Bot build timed out after 180s. Output:\n{Tail(await SafeRead(stderrTask, logger) + await SafeRead(stdoutTask, logger))}"
                );
            }

            string log = await SafeRead(stderrTask, logger) + await SafeRead(stdoutTask, logger);
            if (process.ExitCode != 0)
                throw new ArgumentException(
                    $"Bot failed to build into a Docker image.\n{Tail(log)}"
                );

            return new BuiltBotImage(tag, Tail(log));
        }
        finally
        {
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger?.LogDebug(ex, "Failed to clean up temporary bot build directory {Dir}.", dir);
            }
        }
    }

    private static async Task<string> SafeRead(Task<string> task, ILogger? logger)
    {
        try
        {
            return await task;
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException)
        {
            logger?.LogDebug(ex, "Could not read docker build output stream.");
            return "";
        }
    }

    private static string Tail(string log)
    {
        const int max = 4000;
        string trimmed = log.Trim();
        return trimmed.Length <= max ? trimmed : "...\n" + trimmed[^max..];
    }
}
