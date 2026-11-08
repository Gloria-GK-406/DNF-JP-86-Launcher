using Dfo.Launcher.Mocks;

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    stop.Cancel();
};

return await MockCli.RunAsync(args, Console.Out, Console.Error, stop.Token);
