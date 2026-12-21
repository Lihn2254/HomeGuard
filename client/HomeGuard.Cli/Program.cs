using HomeGuard.Cli;
using HomeGuard.Core.Control;

return await CliApp.RunAsync(args, new ControlClient(), Console.Out, Console.Error, TimeProvider.System).ConfigureAwait(false);
