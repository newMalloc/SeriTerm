using Microsoft.UI.Dispatching;

namespace SeriTerm.App.Common;

internal static class DispatcherQueueExtensions
{
    public static Task EnqueueAsync(this DispatcherQueue queue, Action action,
        DispatcherQueuePriority priority = DispatcherQueuePriority.Normal)
        => queue.EnqueueAsync(() =>
        {
            action();
            return true;
        }, priority);

    public static Task<T> EnqueueAsync<T>(this DispatcherQueue queue, Func<T> action,
        DispatcherQueuePriority priority = DispatcherQueuePriority.Normal)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!queue.TryEnqueue(priority, () =>
            {
                try { completion.SetResult(action()); }
                catch (Exception ex) { completion.SetException(ex); }
            }))
        {
            completion.SetException(new InvalidOperationException("界面线程已停止。"));
        }

        return completion.Task;
    }
}
