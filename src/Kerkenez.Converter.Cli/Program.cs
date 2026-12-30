using Kerkenez.Converter.Cli;

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

return await CliHost.InvokeAsync(
    args,
    Console.Out,
    Console.Error,
    stdin: Console.In,
    cancellationToken: cts.Token);
