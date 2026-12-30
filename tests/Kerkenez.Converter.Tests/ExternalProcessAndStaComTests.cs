using Kerkenez.Converter.Core.Execution;
using Xunit;

namespace Kerkenez.Converter.Tests;

public sealed class ExternalProcessAndStaComTests
{
    [Fact]
    public async Task ExternalProcessRunner_CapturesStdoutAndExitCode()
    {
        var runner = new ExternalProcessRunner();
        var lines = new List<string>();

        var result = await runner.RunAsync(new ProcessRunRequest(
            "cmd.exe",
            ["/c", "echo hello-kconv"],
            Timeout: TimeSpan.FromSeconds(5),
            OnStdoutLine: l => lines.Add(l)));

        Assert.Equal(0, result.ExitCode);
        Assert.False(result.TimedOut);
        Assert.False(result.WasCancelled);
        Assert.Contains("hello-kconv", result.StandardOutput);
        Assert.Contains(lines, l => l.Contains("hello-kconv"));
    }

    [Fact]
    public async Task ExternalProcessRunner_CapturesNonZeroExitAndStderr()
    {
        var runner = new ExternalProcessRunner();
        var result = await runner.RunAsync(new ProcessRunRequest(
            "cmd.exe",
            ["/c", "echo boom 1>&2 && exit /b 42"],
            Timeout: TimeSpan.FromSeconds(5)));

        Assert.Equal(42, result.ExitCode);
        Assert.Contains("boom", result.StandardError);
    }

    [Fact]
    public async Task ExternalProcessRunner_KillsProcessOnTimeout()
    {
        var runner = new ExternalProcessRunner();
        var result = await runner.RunAsync(new ProcessRunRequest(
            "cmd.exe",
            ["/c", "ping -n 30 127.0.0.1 >nul"],
            Timeout: TimeSpan.FromMilliseconds(250)));

        Assert.True(result.TimedOut);
        Assert.False(result.WasCancelled);
    }

    [Fact]
    public async Task StaComRunner_ExecutesOnStaThread_AndPropagatesExceptions()
    {
        var runner = new StaComRunner();

        var state = await runner.RunAsync(_ => Thread.CurrentThread.GetApartmentState(), TimeSpan.FromSeconds(5));
        Assert.Equal(ApartmentState.STA, state);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runner.RunAsync<int>(_ => throw new InvalidOperationException("com fail"), TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task StaComRunner_InvokesTimeoutCleanup_AndComCleanupIsSafe()
    {
        var runner = new StaComRunner();
        var cleanupCalled = false;

        await Assert.ThrowsAsync<TimeoutException>(() =>
            runner.RunAsync<int>(
                ct =>
                {
                    Thread.Sleep(500);
                    ct.ThrowIfCancellationRequested();
                    return 1;
                },
                TimeSpan.FromMilliseconds(80),
                onTimeoutCleanup: () => cleanupCalled = true));

        Assert.True(cleanupCalled);

        ComCleanup.SafeFinalRelease(null);
        ComCleanup.SafeFinalRelease(new object());
    }
}
