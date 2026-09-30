using System.ServiceProcess;
using System.Windows;

namespace ComunicadorInterno.Client;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (ClientCli.TryHandle(args, out var code))
            return code;

        if (HasFlag(args, "--service") || HasFlag(args, "service"))
        {
            ServiceBase.Run(new ClientWindowsService());
            return 0;
        }

        // Modo agente (padrão quando lançado pelo serviço, ou --agent / execução direta)
        var app = new App();
        app.InitializeComponent();
        app.Run();
        return 0;
    }

    private static bool HasFlag(string[] args, string name) =>
        args.Any(a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
}
