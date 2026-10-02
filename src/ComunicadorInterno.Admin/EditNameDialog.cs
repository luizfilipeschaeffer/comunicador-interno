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

    public EditNameDialog(string currentName)
    {
        Title = "Editar nome";
        Width = 420;
        SizeToContent = SizeToContent.Height;
        MinHeight = 200;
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

        var box = new WpfTextBox
        {
            Text = currentName,
            Height = 36,
            FontSize = 16,
            Padding = new Thickness(8, 6, 8, 6),
            Margin = new Thickness(0, 0, 0, 20)
        };
        root.Children.Add(box);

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
            ResultName = box.Text.Trim();
            if (ResultName.Length < 2)
            {
                System.Windows.MessageBox.Show(this, "Informe um nome com pelo menos 2 caracteres.", Title);
                return;
            }
            DialogResult = true;
            Close();
        };
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        root.Children.Add(buttons);
        Content = root;
        Loaded += (_, _) =>
        {
            box.Focus();
            box.SelectAll();
        };
    }
}
