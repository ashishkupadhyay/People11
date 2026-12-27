using System.Collections.Concurrent;

namespace People.Core.Tests;

/// <summary>
/// A stand-in for the app's UI thread: one thread with its own <see cref="SynchronizationContext"/>, so
/// that every await in the code under test comes back to it, as it does on the DispatcherQueue. Code
/// that keeps its state on the UI thread (the <see cref="Engine.Composer"/>) is tested here, not on the
/// thread pool, where its continuations would race with the test's own calls (a link preview set again
/// after a send cleared it, 1 run in 20 under load, 2026-12-27).
/// </summary>
internal static class UiThread
{
    public static Task RunAsync(Func<Task> body)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var context = new Context();
            SynchronizationContext.SetSynchronizationContext(context);
            Task task;
            try
            {
                task = body();
            }
            catch (Exception ex)
            {
                done.SetException(ex);
                return;
            }
            task.ContinueWith(_ => context.Complete(), TaskScheduler.Default);
            context.Run();
            if (context.Thrown is { } thrown) done.SetException(thrown);
            else if (task.IsFaulted) done.SetException(task.Exception!.InnerExceptions);
            else if (task.IsCanceled) done.SetCanceled();
            else done.SetResult();
        })
        {
            IsBackground = true,
            Name = "Stand-in UI thread",
        };
        thread.Start();
        return done.Task;
    }

    private sealed class Context : SynchronizationContext
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = new();

        /// <summary>Work posted after the test ended (a fetch it left running) is dropped, as a closed window's would be.</summary>
        public override void Post(SendOrPostCallback d, object? state)
        {
            try
            {
                _queue.Add((d, state));
            }
            catch (InvalidOperationException)
            {
            }
        }

        public override void Send(SendOrPostCallback d, object? state) => throw new NotSupportedException("The stand-in UI thread only takes posts.");

        public void Run()
        {
            foreach (var (callback, state) in _queue.GetConsumingEnumerable())
            {
                try
                {
                    callback(state);
                }
                catch (Exception ex)
                {
                    // Thrown on the stand-in UI thread itself, as the app's would end it: the test fails.
                    Thrown ??= ex;
                }
            }
        }

        public void Complete() => _queue.CompleteAdding();

        /// <summary>The first exception a posted callback threw.</summary>
        public Exception? Thrown { get; private set; }
    }
}
