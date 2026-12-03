using System.IO;
using System.Windows;
using ComunicadorInterno.Shared;
using Microsoft.Win32;

namespace ComunicadorInterno.Installer;

public partial class MainWindow : Window
{
    private enum Step { Welcome, Runtime, Products, InstallLocation, AdminToken, ClientConfig, Progress, Done }

    private Step _step = Step.Welcome;
    private InstallEngine.CapturedIdentity? _captured;
    private bool _clientAlready;
    private bool _busy;
    private bool _installOk;

    private bool WantsAdmin =>
        AdminCheck.IsChecked == true || AdminSimpleCheck.IsChecked == true;

    public MainWindow()
    {
        InitializeComponent();
        ClientCheck.Checked += ProductCheck_Changed;
        ClientCheck.Unchecked += ProductCheck_Changed;
        AdminCheck.Checked += ProductCheck_Changed;
        AdminCheck.Unchecked += ProductCheck_Changed;
        AdminSimpleCheck.Checked += ProductCheck_Changed;
        AdminSimpleCheck.Unchecked += ProductCheck_Changed;
        ReuseCheck.Checked += ReuseCheck_Changed;
        ReuseCheck.Unchecked += ReuseCheck_Changed;
        Loaded += (_, _) => Init();
    }

    private void Init()
    {
        foreach (var s in InstallEngine.Sectors)
            SectorCombo.Items.Add(s);
        SectorCombo.SelectedIndex = 0;

        _clientAlready = InstallEngine.IsClientInstalled();
        _captured = InstallEngine.TryCaptureIdentity();

        if (_clientAlready)
        {
            ExistingPanel.Visibility = Visibility.Visible;
            ExistingTitle.Text = "Instalação existente detectada";
            if (_captured is not null)
            {
                ExistingDetails.Text =
                    $"{_captured.FullName}  ·  {_captured.SectorName}" +
                    (_captured.IsManager ? "  ·  Gestor" : "");
                ReuseCheck.IsChecked = true;
                ApplyReuseState();
            }
            else
            {
                ExistingDetails.Text = "Não foi possível recuperar os dados. Informe-os abaixo.";
                ReuseCheck.Visibility = Visibility.Collapsed;
            }
        }

        // Máquinas instaladas antes do ARP (ou registro falho): reparar ao abrir o Install.exe
        if (ArpRegistration.TryRepairIfNeeded())
        {
            /* silencioso — produto passa a constar em appwiz.cpl */
        }

        PrefillInstallDirs();
        ProductCheck_Changed(this, new RoutedEventArgs());
        ShowStep(Step.Welcome);
    }

    private void PrefillInstallDirs()
    {
        ClientDirBox.Text = InstallEngine.InstallDir;
        AdminDirBox.Text = AppSelfInstall.ResolveUserInstallDir("Admin");
        AdminSimpleDirBox.Text = AppSelfInstall.ResolveUserInstallDir("AdminSimple");
    }

    private void ShowStep(Step step)
    {
        _step = step;
        StepWelcome.Visibility = step == Step.Welcome ? Visibility.Visible : Visibility.Collapsed;
        StepRuntime.Visibility = step == Step.Runtime ? Visibility.Visible : Visibility.Collapsed;
        StepProducts.Visibility = step == Step.Products ? Visibility.Visible : Visibility.Collapsed;
        StepLocation.Visibility = step == Step.InstallLocation ? Visibility.Visible : Visibility.Collapsed;
        StepAdminToken.Visibility = step == Step.AdminToken ? Visibility.Visible : Visibility.Collapsed;
        StepClient.Visibility = step == Step.ClientConfig ? Visibility.Visible : Visibility.Collapsed;
        StepProgress.Visibility = step == Step.Progress ? Visibility.Visible : Visibility.Collapsed;
        StepDone.Visibility = step == Step.Done ? Visibility.Visible : Visibility.Collapsed;

        BackBtn.IsEnabled = step is Step.Runtime or Step.Products or Step.InstallLocation
            or Step.AdminToken or Step.ClientConfig;
        NextBtn.IsEnabled = !_busy;

        HeaderSub.Text = step switch
        {
            Step.Welcome => "Assistente de instalação",
            Step.Runtime => "Pré-requisitos",
            Step.Products => "Componentes",
            Step.InstallLocation => "Local de instalação",
            Step.AdminToken => "Admin token",
            Step.ClientConfig => "Client",
            Step.Progress => "Instalação em andamento",
            Step.Done => "Concluído",
            _ => ""
        };

        StepIndicator.Text = step switch
        {
            Step.Welcome => "Início",
            Step.Runtime => "1",
            Step.Products => "2",
            Step.InstallLocation => "Pasta",
            Step.AdminToken => "Admin",
            Step.ClientConfig => "Client",
            Step.Progress => "",
            Step.Done => "",
            _ => ""
        };

        NextBtn.Content = step switch
        {
            Step.Welcome => "Avançar",
            Step.Runtime => DotNetRuntime.IsInstalled() ? "Avançar" : "Continuar",
            Step.Products => "Avançar",
            Step.InstallLocation => "Avançar",
            Step.AdminToken => ClientCheck.IsChecked == true ? "Avançar" : "Instalar",
            Step.ClientConfig => "Instalar",
            Step.Progress => "Aguarde…",
            Step.Done => "Fechar",
            _ => "Avançar"
        };

        if (step == Step.Runtime)
            RefreshRuntimeUi();
        if (step == Step.Products)
            ProductCheck_Changed(this, new RoutedEventArgs());
        if (step == Step.InstallLocation)
            RefreshLocationPanels();
        if (step == Step.Progress)
        {
            BackBtn.IsEnabled = false;
            NextBtn.IsEnabled = false;
        }
    }

    private void RefreshLocationPanels()
    {
        ClientLocationPanel.Visibility = ClientCheck.IsChecked == true
            ? Visibility.Visible : Visibility.Collapsed;
        AdminLocationPanel.Visibility = AdminCheck.IsChecked == true
            ? Visibility.Visible : Visibility.Collapsed;
        AdminSimpleLocationPanel.Visibility = AdminSimpleCheck.IsChecked == true
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BrowseClientDir_Click(object sender, RoutedEventArgs e) =>
        BrowseInto(ClientDirBox, "Client");

    private void BrowseAdminDir_Click(object sender, RoutedEventArgs e) =>
        BrowseInto(AdminDirBox, "Admin");

    private void BrowseAdminSimpleDir_Click(object sender, RoutedEventArgs e) =>
        BrowseInto(AdminSimpleDirBox, "AdminSimple");

    private void BrowseInto(System.Windows.Controls.TextBox box, string leaf)
    {
        var dlg = new OpenFolderDialog
        {
            Title = "Escolher pasta de instalação — " + leaf,
            Multiselect = false
        };
        var current = box.Text?.Trim();
        if (!string.IsNullOrWhiteSpace(current) && Directory.Exists(current))
            dlg.InitialDirectory = current;
        if (dlg.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dlg.FolderName))
            return;

        var chosen = dlg.FolderName.Trim();
        var endsWithLeaf = string.Equals(
            Path.GetFileName(chosen.TrimEnd('\\', '/')),
            leaf,
            StringComparison.OrdinalIgnoreCase);
        box.Text = endsWithLeaf ? chosen : Path.Combine(chosen, leaf);
    }

    private void RefreshRuntimeUi()
    {
        if (DotNetRuntime.IsInstalled())
        {
            RuntimeStatus.Text = ".NET 8 Desktop Runtime instalado";
            RuntimeStatus.Foreground = System.Windows.Media.Brushes.DarkGreen;
            RuntimeDetail.Text = "O pré-requisito foi atendido. Clique em Avançar para continuar.";
            RuntimeInstallBtn.Visibility = Visibility.Collapsed;
        }
        else
        {
            RuntimeStatus.Text = ".NET 8 Desktop Runtime não encontrado";
            RuntimeStatus.Foreground = System.Windows.Media.Brushes.DarkRed;
            RuntimeDetail.Text = "Clique no botão abaixo para instalar o pré-requisito.";
            RuntimeInstallBtn.Visibility = Visibility.Visible;
        }
    }

    private async void RuntimeInstall_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true;
        RuntimeInstallBtn.IsEnabled = false;
        NextBtn.IsEnabled = false;
        try
        {
            var progress = new Progress<string>(msg => RuntimeDetail.Text = msg);
            await DotNetRuntime.InstallAsync(progress);
            RefreshRuntimeUi();
            MessageBox.Show("Runtime instalado com sucesso.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
            RefreshRuntimeUi();
        }
        finally
        {
            _busy = false;
            RuntimeInstallBtn.IsEnabled = true;
            NextBtn.IsEnabled = true;
            ShowStep(Step.Runtime);
        }
    }

    private void ProductCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (ProductsHint is null || ClientCheck is null || AdminCheck is null
            || AdminSimpleCheck is null || NextBtn is null)
            return;

        var selected = new List<string>();
        if (ClientCheck.IsChecked == true) selected.Add("Client");
        if (AdminCheck.IsChecked == true) selected.Add("Admin");
        if (AdminSimpleCheck.IsChecked == true) selected.Add("Admin Simples");

        ProductsHint.Text = selected.Count == 0
            ? "Selecione ao menos um componente."
            : "Será instalado: " + string.Join(", ", selected) + ".";

        if (_step == Step.Products)
            NextBtn.Content = "Avançar";
    }

    private void ReuseCheck_Changed(object sender, RoutedEventArgs e) => ApplyReuseState();

    private void ApplyReuseState()
    {
        if (NameBox is null || SectorCombo is null || GestorCheck is null || ReuseCheck is null)
            return;

        var reuse = ReuseCheck.IsChecked == true && _captured is not null;
        if (reuse)
        {
            NameBox.Text = _captured!.FullName;
            GestorCheck.IsChecked = _captured.IsManager;
            var idx = Array.IndexOf(InstallEngine.Sectors, _captured.SectorName);
            if (idx >= 0) SectorCombo.SelectedIndex = idx;
        }

        NameBox.IsEnabled = !reuse;
        SectorCombo.IsEnabled = !reuse;
        GestorCheck.IsEnabled = !reuse;
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        ShowStep(_step switch
        {
            Step.Runtime => Step.Welcome,
            Step.Products => Step.Runtime,
            Step.InstallLocation => Step.Products,
            Step.AdminToken => Step.InstallLocation,
            Step.ClientConfig => WantsAdmin ? Step.AdminToken : Step.InstallLocation,
            _ => _step
        });
    }

    private async void Next_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;

        switch (_step)
        {
            case Step.Welcome:
                ShowStep(Step.Runtime);
                break;

            case Step.Runtime:
                if (!DotNetRuntime.IsInstalled())
                {
                    var r = MessageBox.Show(
                        "O .NET 8 Desktop Runtime não foi detectado.\n\nDeseja continuar mesmo assim?",
                        Title, MessageBoxButton.YesNo, MessageBoxImage.Warning);
                    if (r != MessageBoxResult.Yes) return;
                }
                ShowStep(Step.Products);
                break;

            case Step.Products:
                if (ClientCheck.IsChecked != true
                    && AdminCheck.IsChecked != true
                    && AdminSimpleCheck.IsChecked != true)
                {
                    MessageBox.Show("Selecione ao menos um componente.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                ShowStep(Step.InstallLocation);
                break;

            case Step.InstallLocation:
                if (!ValidateInstallDirs()) return;
                if (WantsAdmin)
                    ShowStep(Step.AdminToken);
                else if (ClientCheck.IsChecked == true)
                    ShowStep(Step.ClientConfig);
                else
                    await RunInstallAsync();
                break;

            case Step.AdminToken:
                if (!ValidateAdminTokenField()) return;
                if (ClientCheck.IsChecked == true)
                    ShowStep(Step.ClientConfig);
                else
                    await RunInstallAsync();
                break;

            case Step.ClientConfig:
                if (!ValidateClientFields()) return;
                if (WantsAdmin && !ValidateAdminTokenField()) return;
                if (!ValidateInstallDirs()) return;
                await RunInstallAsync();
                break;

            case Step.Done:
                Close();
                break;
        }
    }

    private bool ValidateInstallDirs()
    {
        if (ClientCheck.IsChecked == true && !ValidateOneInstallDir(ClientDirBox.Text, "Client"))
            return false;
        if (AdminCheck.IsChecked == true && !ValidateOneInstallDir(AdminDirBox.Text, "Admin"))
            return false;
        if (AdminSimpleCheck.IsChecked == true
            && !ValidateOneInstallDir(AdminSimpleDirBox.Text, "Admin Simples"))
            return false;
        return true;
    }

    private bool ValidateOneInstallDir(string? path, string label)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            MessageBox.Show($"Informe a pasta de instalação do {label}.", Title,
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        try
        {
            var full = Path.GetFullPath(path.Trim());
            var parent = Path.GetDirectoryName(full.TrimEnd('\\', '/'));
            if (string.IsNullOrWhiteSpace(parent))
            {
                MessageBox.Show($"Pasta inválida para {label}.", Title,
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }

            if (!Directory.Exists(full))
                Directory.CreateDirectory(full);

            var probe = Path.Combine(full, ".ci-write-probe");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"Não foi possível usar a pasta do {label}:\n{ex.Message}",
                Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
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

    /// <summary>Admin / Admin Simples em execução travam a cópia do exe — pede para fechar.</summary>
    private bool EnsureAdminAppsClosedForInstall()
    {
        var open = new List<string>();
        if (AdminCheck.IsChecked == true
            && InstallEngine.IsProcessRunning("ComunicadorInterno.Admin"))
            open.Add("Admin");
        if (AdminSimpleCheck.IsChecked == true
            && InstallEngine.IsProcessRunning("ComunicadorInterno.AdminSimple"))
            open.Add("Admin Simples");
        if (open.Count == 0)
            return true;

        var names = open.Count == 1
            ? "o " + open[0]
            : "o " + open[0] + " e o " + open[1];
        MessageBox.Show(
            $"Feche {names} para continuar a instalação.",
            Title,
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
        return false;
    }

    private bool ValidateClientFields()
    {
        if (SectorCombo.SelectedItem is not string)
        {
            MessageBox.Show("Selecione o setor.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        if (string.IsNullOrWhiteSpace(NameBox.Text))
        {
            MessageBox.Show("Informe o nome.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        if (string.IsNullOrWhiteSpace(TokenBox.Text))
        {
            MessageBox.Show("Informe o TOKEN.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        return true;
    }

    private async Task RunInstallAsync()
    {
        if (WantsAdmin && !InstallEngine.ValidateAdminToken(AdminTokenBox.Text))
        {
            MessageBox.Show("Admin token inválido.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!EnsureAdminAppsClosedForInstall())
            return;

        _busy = true;
        _installOk = true;
        ShowStep(Step.Progress);
        StatusText.Text = "";
        AppendStatus("Iniciando instalação…");

        try
        {
            var clientDir = ClientDirBox.Text.Trim();
            var adminDir = AdminDirBox.Text.Trim();
            var adminSimpleDir = AdminSimpleDirBox.Text.Trim();

            if (ClientCheck.IsChecked == true)
            {
                AppendStatus(_clientAlready
                    ? ">>> Client: reinstalando…"
                    : ">>> Client: instalando…");
                AppendStatus("Destino: " + clientDir);
                var clientExe = await Task.Run(InstallEngine.ExtractClient);
                AppendStatus("Pacote: " + clientExe);

                var result = await InstallEngine.RunClientInstallAsync(
                    clientExe,
                    TokenBox.Text.Trim(),
                    NameBox.Text.Trim(),
                    (string)SectorCombo.SelectedItem,
                    GestorCheck.IsChecked == true,
                    installDir: clientDir,
                    onLine: line => Dispatcher.Invoke(() => AppendStatus(line)));

                // Saída já foi espelhada linha a linha no painel do instalador.
                if (result.ExitCode != 0)
                {
                    _installOk = false;
                    AppendStatus("FALHA no Client (código " + result.ExitCode + ").");
                }
                else
                {
                    AppendStatus("OK — Client instalado.");
                    _clientAlready = true;
                    try
                    {
                        InstallEngine.EnsureClientOnMachinePath(clientDir);
                        AppendStatus("PATH: " + clientDir);
                    }
                    catch (Exception ex)
                    {
                        AppendStatus("Aviso PATH: " + ex.Message);
                    }
                }
            }

            if (AdminCheck.IsChecked == true)
            {
                AppendStatus(">>> Admin: instalando…");
                var adminExe = await Task.Run(() => InstallEngine.InstallAdminFromPayload(adminDir));
                AppendStatus("Destino: " + adminExe);
                InstallEngine.LaunchExe(adminExe);
                AppendStatus("OK — Admin instalado.");
            }

            if (AdminSimpleCheck.IsChecked == true)
            {
                AppendStatus(">>> Admin Simples: instalando…");
                var simpleExe = await Task.Run(
                    () => InstallEngine.InstallAdminSimpleFromPayload(adminSimpleDir));
                AppendStatus("Destino: " + simpleExe);
                InstallEngine.LaunchExe(simpleExe);
                AppendStatus("OK — Admin Simples instalado.");
            }

            if (_installOk)
            {
                try
                {
                    ArpRegistration.Sync();
                    AppendStatus("Registrado em Programas e Recursos (uma entrada por componente, com pasta real).");
                }
                catch (Exception ex)
                {
                    _installOk = false;
                    AppendStatus("ERRO ao registrar em Programas e Recursos: " + ex.Message);
                }
            }
        }
        catch (Exception ex)
        {
            _installOk = false;
            AppendStatus("ERRO: " + ex.Message);
        }
        finally
        {
            _busy = false;
            ProgressBar.IsIndeterminate = false;
            ProgressBar.Value = 100;
            DoneTitle.Text = _installOk ? "Instalação concluída" : "Instalação incompleta";
            DoneBody.Text = _installOk
                ? "Os componentes selecionados foram instalados com sucesso.\nPara remover: Configurações → Aplicativos (cada componente aparece com a pasta de instalação)."
                : "Ocorreu uma falha durante a instalação. Verifique o TOKEN e as permissões de administrador.";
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
        StatusScroll.ScrollToEnd();
    }
}
