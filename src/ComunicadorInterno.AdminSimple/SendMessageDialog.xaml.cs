using System.Windows;
using System.Windows.Media;
using ComunicadorInterno.Shared;

namespace ComunicadorInterno.AdminSimple;

public partial class SendMessageDialog : Window
{
    public MessageTemplateDto? SelectedTemplate { get; private set; }

    public SendMessageDialog(string personName, IReadOnlyList<MessageTemplateDto> templates)
    {
        InitializeComponent();
        TitleText.Text = $"Chamar {personName}";
        TemplateList.ItemsSource = templates.Select(TemplateChoiceVm.From).ToList();
        if (templates.Count > 0)
            TemplateList.SelectedIndex = 0;
    }

    private void Send_Click(object sender, RoutedEventArgs e)
    {
        if (TemplateList.SelectedItem is not TemplateChoiceVm choice)
        {
            System.Windows.MessageBox.Show("Selecione uma mensagem.");
            return;
        }

        SelectedTemplate = choice.Template;
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}

public sealed class TemplateChoiceVm
{
    public required MessageTemplateDto Template { get; init; }
    public string Title => Template.Title;
    public required SolidColorBrush BackgroundBrush { get; init; }
    public required SolidColorBrush TitleBrush { get; init; }

    public static TemplateChoiceVm From(MessageTemplateDto t)
    {
        var bg = BrushFromHex(t.BackgroundHex, "#2F6FED");
        var light = IsLight(bg.Color);
        return new TemplateChoiceVm
        {
            Template = t,
            BackgroundBrush = bg,
            TitleBrush = BrushFromHex(light ? "#1A2332" : "#F2F5F9", "#F2F5F9")
        };
    }

    private static bool IsLight(System.Windows.Media.Color c) =>
        (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0 > 0.55;

    private static SolidColorBrush BrushFromHex(string? hex, string fallback)
    {
        try
        {
            var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(
                string.IsNullOrWhiteSpace(hex) ? fallback : hex)!;
            if (brush.CanFreeze) brush.Freeze();
            return brush;
        }
        catch
        {
            var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(fallback)!;
            if (brush.CanFreeze) brush.Freeze();
            return brush;
        }
    }
}
