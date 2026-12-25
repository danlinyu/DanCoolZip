using System.Windows;

namespace DanCoolZip;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is ["--cli", .. var commands])
        {
            Shutdown(CommandLine.Run(commands));
            return;
        }
        if (e.Args is ["--register"] or ["--unregister"])
        {
            try
            {
                if (e.Args[0] == "--register") ExplorerIntegration.Install(Environment.ProcessPath!);
                else ExplorerIntegration.Remove();
                Shutdown(0);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.Message);
                Shutdown(1);
            }
            return;
        }
        new MainWindow().Show();
    }
}
