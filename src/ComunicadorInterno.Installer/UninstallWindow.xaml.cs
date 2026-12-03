using System.Windows;

namespace ComunicadorInterno.Installer;

public partial class UninstallWindow : Window
{
    private enum Step { Welcome, Products, AdminToken, Progress, Done }

    private Step _step = Step.Welcome;
    private bool _busy;
    private bool _ok = true;
    private readonly HashSet<string> _focusApps;

    public UninstallWindow(string? appArg = null)
    {
        _focusApps = ParseFocusApps(appArg);
        InitializeComponent();
        Loaded += (_, _) => Init();
    }

    private void Init()
    {
        var client = InstallEngine.IsClientInstalled();
        var admin = InstallEngine.IsAdminInstalled();
        var simple = InstallEngine.IsAdminSimpleInstalled();
        var focus = _focusApps.Count > 0;

        ClientCheck.IsChecked = client && (!focus || _focusApps.Contains("client"));
        AdminCheck.IsChecked = admin && (!focus || _focusApps.Contains("admin"));
        AdminSimpleCheck.IsChecked = simple && (!focus || _focusApps.Contains("admin-simple"));
        ClientCheck.IsEnabled = client;
        AdminCheck.IsEnabled = admin;
        AdminSimpleCheck.IsEnabled = simple;

        if (!client && !admin && !simple)
            ProductsHint.Text = "Nenhum componente instalado foi encontrado.";
        else if (focus)
            ProductsHint.Text = "Componente aberto a partir de Programas e Recursos. Confirme a remoção.";
        else
            ProductsHint.Text = "Os itens marcados serão removidos.";

        ClientCheck.Checked += (_, _) => RefreshHint();
        ClientCheck.Unchecked += (_, _) => RefreshHint();
        AdminCheck.Checked += (_, _) => RefreshHint();
        AdminCheck.Unchecked += (_, _) => RefreshHint();
        AdminSimpleCheck.Checked += (_, _) => RefreshHint();
        AdminSimpleCheck.Unchecked += (_, _) => RefreshHint();

        ShowStep(Step.Welcome);
    }

    private void RefreshHint()
    {
        var selected = new List<string>();
        if (ClientCheck.IsChecked == true) selected.Add("Client");
        if (AdminCheck.IsChecked == true) selected.Add("Admin");
        if (AdminSimpleCheck.IsChecked == true) selected.Add("Admin Simples");

        ProductsHint.Text = selected.Count == 0
            ? "Selecione ao menos um componente."
            : "Será removido: " + string.Join(", ", selected) + ".";
        if (_step == Step.Products)
            NextBtn.Content = "Avançar";
    }

    private void ShowStep(Step step)
    {
        _step = step;
        StepWelcome.Visibility = step == Step.Welcome ? Visibility.Visible : Visibility.Collapsed;
        StepProducts.Visibility = step == Step.Products ? Visibility.Visible : Visibility.Collapsed;
        StepAdminToken.Visibility = step == Step.AdminToken ? Visibility.Visible : Visibility.Collapsed;
        StepProgress.Visibility = step == Step.Progress ? Visibility.Visible : Visibility.Collapsed;
        StepDone.Visibility = step == Step.Done ? Visibility.Visible : Visibility.Collapsed;

        BackBtn.IsEnabled = (step is Step.Products or Step.AdminToken) && !_busy;
        NextBtn.IsEnabled = !_busy;

        HeaderSub.Text = step switch
        {
            Step.Welcome => "Assistente de desinstalação",
            Step.Products => "Seleção de componentes",
            Step.AdminToken => "Admin token",
            Step.Progress => "Remoção em andamento",
            Step.Done => "Concluído",
            _ => ""
        };

        StepIndicator.Text = step switch
        {
            Step.Welcome => "Início",
            Step.Products => "1",
            Step.AdminToken => "2",
            _ => ""
        };

        NextBtn.Content = step switch
        {
            Step.Welcome => "Avançar",
            Step.Products => "Avançar",
            Step.AdminToken => "Desinstalar",
            Step.Progress => "Aguarde…",
            Step.Done => "Fechar",
            _ => "Avançar"
        };

        if (step == Step.Progress)
        {
            BackBtn.IsEnabled = false;
            NextBtn.IsEnabled = false;
        }
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        ShowStep(_step switch
        {
            Step.Products => Step.Welcome,
            Step.AdminToken => Step.Products,
            _ => _step
        });
    }

    private async void Next_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;

        switch (_step)
        {
            case Step.Welcome:
                ShowStep(Step.Products);
                RefreshHint();
                break;

            case Step.Products:
                if (ClientCheck.IsChecked != true
                    && AdminCheck.IsChecked != true
                    && AdminSimpleCheck.IsChecked != true)
                {
                    MessageBox.Show("Selecione ao menos um componente.", Title,
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                ShowStep(Step.AdminToken);
                break;

            case Step.AdminToken:
                if (!ValidateAdminTokenField()) return;

                var confirm = MessageBox.Show(
                    "Confirma a remoção dos componentes selecionados?",
                    Title, MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (confirm != MessageBoxResult.Yes) return;

                await RunUninstallAsync();
                break;

            case Step.Done:
                Close();
                break;
        }
    }

    private bool ValidateAdminTokenField()
    {
        if (string.IsNullOrWhiteSpace(AdminTokenBox.Text))
        {
            MessageBox.Show("Informe o Admin token.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        if (!InstallEngine.ValidateAdminToken(AdminTokenBox.Text))
        {
            MessageBox.Show("Admin token inválido.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        return true;
    }

    private async Task RunUninstallAsync()
    {
        if (!InstallEngine.ValidateAdminToken(AdminTokenBox.Text))
        {
            MessageBox.Show("Admin token inválido.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _busy = true;
        _ok = true;
        ShowStep(Step.Progress);
        StatusText.Text = "";
        AppendStatus("Iniciando desinstalação…");

        var removedAny = false;

        try
        {
            if (ClientCheck.IsChecked == true)
            {
                AppendStatus(">>> Client: removendo…");
                var result = await InstallEngine.RunClientUninstallAsync(
                    onLine: line => Dispatcher.Invoke(() => AppendStatus(line)));
                if (result.ExitCode != 0)
                {
                    _ok = false;
                    AppendStatus("Falha ao remover o Client (código " + result.ExitCode + ").");
                }
                else
                {
                    removedAny = true;
                    AppendStatus("OK — Client removido.");
                }
            }

            if (AdminCheck.IsChecked == true)
            {
                AppendStatus(">>> Admin: removendo…");
                await Task.Run(InstallEngine.UninstallAdmin);
                removedAny = true;
                AppendStatus("OK — Admin removido.");
            }

            if (AdminSimpleCheck.IsChecked == true)
            {
                AppendStatus(">>> Admin Simples: removendo…");
                await Task.Run(InstallEngine.UninstallAdminSimple);
                removedAny = true;
                AppendStatus("OK — Admin Simples removido.");
            }

            if (!InstallEngine.AnyProductInstalled())
            {
                AppendStatus("Removendo registro em Programas e Recursos…");
                ArpRegistration.Unregister();
                ArpRegistration.ScheduleSelfRemoval();
                AppendStatus("OK — entradas removidas.");
            }
            else if (removedAny)
            {
                try
                {
                    ArpRegistration.Sync();
                    AppendStatus("Programas e Recursos atualizado (só o que resta).");
                }
                catch { /* ignore */ }
            }
        }
        catch (Exception ex)
        {
            _ok = false;
            AppendStatus("ERRO: " + ex.Message);
        }
        finally
        {
            _busy = false;
            ProgressBar.IsIndeterminate = false;
            ProgressBar.Value = 100;
            DoneTitle.Text = _ok ? "Desinstalação concluída" : "Desinstalação incompleta";
            DoneBody.Text = _ok
                ? "Os componentes selecionados foram removidos."
                : "Alguns componentes não puderam ser removidos. Execute novamente como administrador.";
            ShowStep(Step.Done);
            NextBtn.IsEnabled = true;
            NextBtn.Content = "Fechar";
        }
    }

    private void AppendStatus(string line)
    {
        if (StatusText.Text.Length > 0)
            StatusText.Text += Environment.NewLine;
        StatusText.Text += line;
    }

    private static HashSet<string> ParseFocusApps(string? raw)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(raw))
            return set;

        foreach (var part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var p = part.ToLowerInvariant();
            if (p is "client") set.Add("client");
            else if (p is "admin") set.Add("admin");
            else if (p is "admin-simple" or "adminsimple") set.Add("admin-simple");
        }
        return set;
    }
}
