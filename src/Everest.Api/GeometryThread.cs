using System.Collections.Concurrent;

namespace Everest.Api;

/// <summary>Runs every geometry call on one dedicated thread: PicoGK and the result cache are not shared between threads.</summary>
public sealed class GeometryThread : IDisposable
{
    readonly BlockingCollection<Action> _work = new();
    readonly Thread _thread;

    public GeometryThread()
    {
        _thread = new Thread(() => { foreach (var a in _work.GetConsumingEnumerable()) a(); })
        { IsBackground = true, Name = "everest-geometry" };
        _thread.Start();
    }

    public Task<T> Run<T>(Func<T> f)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _work.Add(() => { try { tcs.SetResult(f()); } catch (Exception ex) { tcs.SetException(ex); } });
        return tcs.Task;
    }

    public void Dispose() => _work.CompleteAdding();
}
