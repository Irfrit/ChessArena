using System.Threading.Channels;
using BenchmarkDotNet.Attributes;

namespace ChessArena.Benchmarks;

[MemoryDiagnoser]
public class QueueBenchmarks
{
    private readonly Queue<int> _queue = new();
    private readonly object _lock = new();
    private readonly Channel<int> _channel = Channel.CreateBounded<int>(
        new BoundedChannelOptions(1024)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleWriter = false,
            SingleReader = false,
        }
    );

    [Benchmark(OperationsPerInvoke = 1024)]
    public int LockQueue_Roundtrip()
    {
        int acc = 0;
        for (int i = 0; i < 1024; i++)
        {
            lock (_lock)
            {
                _queue.Enqueue(i);
                acc += _queue.Dequeue();
            }
        }
        return acc;
    }

    [Benchmark(OperationsPerInvoke = 1024)]
    public int ChannelSync_Roundtrip()
    {
        int acc = 0;
        for (int i = 0; i < 1024; i++)
        {
            _channel.Writer.TryWrite(i);
            if (_channel.Reader.TryRead(out int v))
                acc += v;
        }
        return acc;
    }

    [Benchmark(OperationsPerInvoke = 1024)]
    public async Task<int> ChannelAsync_Roundtrip()
    {
        int acc = 0;
        for (int i = 0; i < 1024; i++)
        {
            await _channel.Writer.WriteAsync(i);
            acc += await _channel.Reader.ReadAsync();
        }
        return acc;
    }
}
