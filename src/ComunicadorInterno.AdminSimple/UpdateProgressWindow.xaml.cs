using System.Windows;

namespace ComunicadorInterno.AdminSimple;

public partial class UpdateProgressWindow : Window
{
    public UpdateProgressWindow()
    {
        InitializeComponent();
    }

    public void SetProgress(double percent, string? status = null)
    {
        var value = Math.Clamp(percent, 0, 100);
        Bar.Value = value;
        PercentText.Text = $"{value:0}%";
        if (!string.IsNullOrWhiteSpace(status))
            StatusText.Text = status;
    }
}
