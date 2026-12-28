namespace ChessArena.Infrastructure;

using System.ComponentModel;
using System.Diagnostics;
using ChessArena.Application;
using ChessArena.Domain;

public sealed class DockerUciBotFactory : IUciBotFactory
{
    public IMoveProvider Create(string dockerImageTag) => new UciDockerBotPlayer(dockerImageTag);
}

// Runs an untrusted UCI bot in a locked-down Docker container over stdin/stdout pipes.
// ArgumentList avoids shell command injection; DisposeAsync force-kills the container tree.
public sealed class UciDockerBotPlayer(string dockerImageTag) : IMoveProvider, IAsyncDisposable
{
    private Process? _process;
    private bool _initialized;
    private Task? _stderrDrain;

    private async Task EnsureStartedAsync(CancellationToken ct)
    {
        if (_initialized)
            return;

        var psi = new ProcessStartInfo("docker")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        string[] args =
        [
            "run",
            "--rm",
            "-i",
            "--network",
            "none",
            "--memory=256m",
            "--memory-swap=256m",
            "--cpus=1",
            "--pids-limit=32",
            "--read-only",
            "--cap-drop=ALL",
            "--security-opt=no-new-privileges",
            dockerImageTag,
        ];

        foreach (string arg in args)
            psi.ArgumentList.Add(arg);

        _process =
            Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start Docker container.");
        // Keep draining stderr so a chatty bot cannot fill the pipe buffer and block on writes.
        _stderrDrain = DrainAsync(_process.StandardError);

        await _process.StandardInput.WriteLineAsync("uci".AsMemory(), ct);
        await _process.StandardInput.FlushAsync(ct);
        while (
            await _process.StandardOutput.ReadLineAsync(ct) is string line && line.Trim() != "uciok"
        ) { }

        await _process.StandardInput.WriteLineAsync("isready".AsMemory(), ct);
        await _process.StandardInput.FlushAsync(ct);
        while (
            await _process.StandardOutput.ReadLineAsync(ct) is string line
            && line.Trim() != "readyok"
        ) { }

        _initialized = true;
    }

    public async Task<Move> GetBestMoveAsync(
        Board board,
        ReadOnlyMemory<ulong> positionHistory,
        TimeSpan remainingTime,
        TimeSpan increment,
        CancellationToken ct = default
    )
    {
        await EnsureStartedAsync(ct);

        long ms = Math.Max(1, (long)remainingTime.TotalMilliseconds);
        long incMs = (long)increment.TotalMilliseconds;

        await _process!.StandardInput.WriteLineAsync(
            $"position fen {board.ToFen()}".AsMemory(),
            ct
        );
        await _process.StandardInput.WriteLineAsync(
            $"go wtime {ms} btime {ms} winc {incMs} binc {incMs}".AsMemory(),
            ct
        );
        await _process.StandardInput.FlushAsync(ct);

        while (await _process.StandardOutput.ReadLineAsync(ct) is string line)
        {
            if (UciProtocol.ParseBestMoveLine(line) is string uci)
            {
                return UciProtocol.ParseUci(uci, board) ?? default;
            }
        }

        return default;
    }

    internal static async Task DrainAsync(StreamReader reader)
    {
        try
        {
            while (await reader.ReadLineAsync() is not null) { }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // Process closed its stderr while shutting down.
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_process is not null)
        {
            try
            {
                if (!_process.HasExited)
                    _process.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
            {
                // Already exited.
            }
            _process.Dispose();
            _process = null;
        }
        if (_stderrDrain is not null)
            await _stderrDrain;
    }
}
