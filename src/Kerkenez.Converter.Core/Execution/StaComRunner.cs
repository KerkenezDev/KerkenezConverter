using System.Runtime.InteropServices;

namespace Kerkenez.Converter.Core.Execution;

public interface IStaComRunner
{
    Task<T> RunAsync<T>(
        Func<CancellationToken, T> work,
        TimeSpan timeout,
        Action? onTimeoutCleanup = null,
        CancellationToken cancellationToken = default);
}

public sealed class StaComRunner : IStaComRunner
{
    public Task<T> RunAsync<T>(
        Func<CancellationToken, T> work,
        TimeSpan timeout,
        Action? onTimeoutCleanup = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);

        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<T>(cancellationToken);
        }

        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (timeout > TimeSpan.Zero && timeout != Timeout.InfiniteTimeSpan)
        {
            linkedCts.CancelAfter(timeout);
        }

        var completed = 0;

        var registration = linkedCts.Token.Register(() =>
        {
            if (Interlocked.Exchange(ref completed, 1) != 0)
            {
                return;
            }

            try
            {
                onTimeoutCleanup?.Invoke();
            }
            catch
            {
                // Cleanup hook must not mask timeout/cancellation error.
            }

            if (cancellationToken.IsCancellationRequested)
            {
                tcs.TrySetCanceled(cancellationToken);
            }
            else
            {
                tcs.TrySetException(new TimeoutException($"STA COM operation timed out after {timeout}."));
            }
        });

        var thread = new Thread(() =>
        {
            try
            {
                var result = work(linkedCts.Token);
                if (Interlocked.Exchange(ref completed, 1) == 0)
                {
                    tcs.TrySetResult(result);
                }
            }
            catch (OperationCanceledException oce)
            {
                if (Interlocked.Exchange(ref completed, 1) == 0)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        tcs.TrySetCanceled(cancellationToken);
                    }
                    else
                    {
                        tcs.TrySetException(new TimeoutException($"STA COM operation timed out after {timeout}.", oce));
                    }
                }
            }
            catch (Exception ex)
            {
                if (Interlocked.Exchange(ref completed, 1) == 0)
                {
                    tcs.TrySetException(ex);
                }
            }
            finally
            {
                registration.Dispose();
                linkedCts.Dispose();
            }
        })
        {
            IsBackground = true,
            Name = "Kerkenez.StaComWorker"
        };

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        return tcs.Task;
    }
}

public static class ComCleanup
{
    public static void SafeFinalRelease(object? comObject)
    {
        if (comObject is null) return;

        if (OperatingSystem.IsWindows() && Marshal.IsComObject(comObject))
        {
            try
            {
                Marshal.FinalReleaseComObject(comObject);
            }
            catch
            {
                // Best-effort COM release.
            }
        }
    }
}
