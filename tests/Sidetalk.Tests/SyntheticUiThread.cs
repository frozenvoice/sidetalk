using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;

namespace Sidetalk.Tests;

/// <summary>Runs async work on one dedicated thread that resumes continuations, like a WPF dispatcher.</summary>
internal static class SyntheticUiThread
{
    public static void Run(Func<Task> body)
    {
        using var queue = new BlockingCollection<(SendOrPostCallback Callback, object? State)>();
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new QueueContext(queue));
            try
            {
                var task = body();
                task.ContinueWith(_ => queue.CompleteAdding(), TaskScheduler.Default);
                foreach (var (callback, state) in queue.GetConsumingEnumerable()) callback(state);
                task.GetAwaiter().GetResult();
            }
            catch (Exception error) { failure = error; }
        });
        thread.Start();
        thread.Join();
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private sealed class QueueContext(BlockingCollection<(SendOrPostCallback Callback, object? State)> queue) : SynchronizationContext
    {
        public override void Post(SendOrPostCallback callback, object? state) => queue.Add((callback, state));
    }
}
