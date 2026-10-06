using System.Windows;

namespace ComunicadorInterno.Installer;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        try
        {
            var app = new App();
            app.Run();
        }
        catch (Exception ex)
        {
            try
            {
                MessageBox.Show(
                    "Falha ao iniciar o instalador:\n\n" + ex,
                    "Comunicador Interno — Instalador",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            catch { /* ignore */ }
        }
    }
}
