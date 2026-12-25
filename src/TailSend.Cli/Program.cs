using System.Text;
using TailSend.Core;

Console.OutputEncoding = Encoding.UTF8;

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    cancellation.Cancel();
};

var exitCode = await new TailSendCli().RunAsync(args, Console.Out, Console.Error, cancellation.Token);
return exitCode;
