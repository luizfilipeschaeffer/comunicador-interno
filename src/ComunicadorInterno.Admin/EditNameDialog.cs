using System.Windows;
using System.Windows.Controls;
using WpfOrientation = System.Windows.Controls.Orientation;
using WpfButton = System.Windows.Controls.Button;
using WpfTextBox = System.Windows.Controls.TextBox;
using WpfHorizontalAlignment = System.Windows.HorizontalAlignment;

namespace ComunicadorInterno.Admin;

public partial class EditNameDialog : Window
{
    public string ResultName { get; private set; } = "";
    public string ResultNickname { get; private set; } = "";
    public string ResultExtension { get; private set; } = "";

    public EditNameDialog(string currentName, string? currentNickname = null, string? currentExtension = null)
    {
        Title = "Editar nome";
        Width = 420;
        SizeToContent = SizeToContent.Height;
        MinHeight = 280;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        Background = (System.Windows.Media.Brush)FindResource("BgBrush");

        var root = new StackPanel { Margin = new Thickness(20, 20, 20, 20) };
        root.Children.Add(new TextBlock
        {
            Text = "Nome do colaborador",
            FontSize = 14,
            Foreground = (System.Windows.Media.Brush)FindResource("MutedBrush"),
            Margin = new Thickness(0, 0, 0, 8)
        });

        var nameBox = new WpfTextBox
        {
            Text = currentName,
            Height = 36,
            FontSize = 16,
            Padding = new Thickness(8, 6, 8, 6),
            Margin = new Thickness(0, 0, 0, 16)
        };
        root.Children.Add(nameBox);

        root.Children.Add(new TextBlock
        {
            Text = "Apelido (opcional)",
            FontSize = 14,
            Foreground = (System.Windows.Media.Brush)FindResource("MutedBrush"),
            Margin = new Thickness(0, 0, 0, 8)
        });

        var nickBox = new WpfTextBox
        {
            Text = currentNickname ?? "",
            Height = 36,
            FontSize = 16,
            Padding = new Thickness(8, 6, 8, 6),
            Margin = new Thickness(0, 0, 0, 16)
        };
        root.Children.Add(nickBox);

        root.Children.Add(new TextBlock
        {
            Text = "Ramal (opcional)",
            FontSize = 14,
            Foreground = (System.Windows.Media.Brush)FindResource("MutedBrush"),
            Margin = new Thickness(0, 0, 0, 8)
        });

        var extBox = new WpfTextBox
        {
            Text = currentExtension ?? "",
            Height = 36,
            FontSize = 16,
            Padding = new Thickness(8, 6, 8, 6),
            Margin = new Thickness(0, 0, 0, 20)
        };
        root.Children.Add(extBox);

        var buttons = new StackPanel
        {
            Orientation = WpfOrientation.Horizontal,
            HorizontalAlignment = WpfHorizontalAlignment.Right,
            Margin = new Thickness(0, 0, 0, 4)
        };
        var cancel = new WpfButton
        {
            Content = "Cancelar",
            Width = 100,
            Height = 36,
            Margin = new Thickness(0, 0, 8, 0),
            IsCancel = true
        };
        cancel.Click += (_, _) => { DialogResult = false; Close(); };
        var ok = new WpfButton
        {
            Content = "Salvar",
            Width = 100,
            Height = 36,
            IsDefault = true,
            Background = (System.Windows.Media.Brush)FindResource("AccentBrush"),
            Foreground = System.Windows.Media.Brushes.White,
            BorderThickness = new Thickness(0)
        };
        ok.Click += (_, _) =>
        {
            ResultName = nameBox.Text.Trim();
            if (ResultName.Length < 2)
            {
                System.Windows.MessageBox.Show(this, "Informe um nome com pelo menos 2 caracteres.", Title);
                return;
            }
            ResultNickname = nickBox.Text.Trim();
            ResultExtension = extBox.Text.Trim();
            DialogResult = true;
            Close();
        };
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        root.Children.Add(buttons);
        Content = root;
        Loaded += (_, _) =>
        {
            nameBox.Focus();
            nameBox.SelectAll();
        };
    }
}
