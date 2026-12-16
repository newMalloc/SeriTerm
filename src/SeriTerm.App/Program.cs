using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using SeriTerm.App.Services.Mcp;

namespace SeriTerm.App;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Contains(McpStdioBridge.Argument, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                return McpStdioBridge.RunAsync().GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                App.WriteErrorLog(ex);
                return 1;
            }
        }

        WinRT.ComWrappersSupport.InitializeComWrappers();
        App? application = null;
        Application.Start(initialization =>
        {
            var queue = DispatcherQueue.GetForCurrentThread();
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(queue));
            application = new App();
        });
        application?.DisposeServices();
        return Environment.ExitCode;
    }
}
