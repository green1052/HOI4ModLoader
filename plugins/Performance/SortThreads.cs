using System.Runtime.ExceptionServices;

namespace Performance;

/// <summary>
/// The render sort's own threads. They take chunk numbers from one counter, the calling thread among them, and sleep
/// as soon as nothing is left, without spinning first. While one sort runs, a second one is sorted by its caller
/// alone. No thread is pinned hard: the fast cores are made its CPU set where the CPU's cores differ.
/// </summary>
internal sealed class SortThreads<TState> where TState : struct
{
    private const int Chunks = 4;

    // A spin count of 0: a thread without work waits at once.
    private readonly ManualResetEventSlim _go = new(false, 0), _done = new(false, 0);
    private readonly int _count;
    private Thread[]? _threads; // made on the first sort
    private Action<TState, int>? _chunk;
    private TState _state;
    private int _chunks, _next, _left, _busy;
    private ExceptionDispatchInfo? _failure;

    /// <summary>A pool of <paramref name="threads"/> own threads, made on its first <see cref="Run"/>.</summary>
    internal SortThreads(int threads) => _count = threads;

    /// <summary>
    /// Sorts four chunks with <paramref name="chunk"/>(state, number) on the pool's threads and the calling one, and
    /// returns once all are done. While another sort runs on the pool, the chunks run here, one after the other.
    /// A chunk that throws has its exception thrown here, once every chunk is done.
    /// </summary>
    internal void Run(TState state, Action<TState, int> chunk)
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
        {
            for (var c = 0; c < Chunks; c++) chunk(state, c);
            return;
        }
        try
        {
            _threads ??= Start();
            _chunk = chunk;
            _state = state;
            _failure = null;
            Volatile.Write(ref _chunks, Chunks);
            Volatile.Write(ref _left, Chunks);
            _done.Reset();
            Volatile.Write(ref _next, 0); // last: a thread taking a number from here on is in this sort
            _go.Set();
            try { Take(); }
            finally { _done.Wait(); } // whatever happens to this thread's chunks, the others' are over before it returns
            _failure?.Throw();
        }
        finally
        {
            _go.Reset();
            Volatile.Write(ref _busy, 0);
        }
    }

    /// <summary>Takes chunk numbers until none are left. The number first, so a thread woken late by an earlier sort lands in the current one.</summary>
    private void Take()
    {
        int c;
        while ((c = Interlocked.Increment(ref _next) - 1) < Volatile.Read(ref _chunks))
        {
            try { Volatile.Read(ref _chunk)!(_state, c); }
            catch (Exception e) { Interlocked.CompareExchange(ref _failure, ExceptionDispatchInfo.Capture(e), null); }
            finally { if (Interlocked.Decrement(ref _left) == 0) _done.Set(); }
        }
    }

    private Thread[] Start()
    {
        var threads = new Thread[_count];
        for (var i = 0; i < threads.Length; i++) threads[i] = new Thread(Loop) { IsBackground = true, Name = "render sort" };
        foreach (var thread in threads) thread.Start();
        return threads;
    }

    private void Loop()
    {
        Cpu.SteerCurrentToFastCores(false);
        for (;;)
        {
            _go.Wait();
            Take();
        }
    }
}
