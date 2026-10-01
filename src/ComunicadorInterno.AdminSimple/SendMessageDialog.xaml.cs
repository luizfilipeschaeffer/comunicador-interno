using System.Windows;
using ComunicadorInterno.Shared;

namespace ComunicadorInterno.AdminSimple;

public partial class SendMessageDialog : Window
{
    public MessageTemplateDto? SelectedTemplate { get; private set; }

    public SendMessageDialog(string personName, IReadOnlyList<MessageTemplateDto> templates)
    {
        InitializeComponent();
        TitleText.Text = $"Chamar {personName}";
        TemplateList.ItemsSource = templates;
        if (templates.Count > 0)
            TemplateList.SelectedIndex = 0;
    }

    private void Send_Click(object sender, RoutedEventArgs e)
    {
        if (TemplateList.SelectedItem is not MessageTemplateDto template)
        {
            System.Windows.MessageBox.Show("Selecione uma mensagem.");
            return;
        }

        SelectedTemplate = template;
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
