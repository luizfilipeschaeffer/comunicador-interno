using System.Windows;
using System.Windows.Media;
using ComunicadorInterno.Shared;
using Forms = System.Windows.Forms;
using WpfButton = System.Windows.Controls.Button;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfCursors = System.Windows.Input.Cursors;

namespace ComunicadorInterno.Client;

public partial class CallOverlayWindow : Window
{
    private readonly Action<string> _onResponded;
    private bool _responded;

    public CallOverlayWindow(CallEventDto call, Forms.Screen screen, Action<string> onResponded)
    {
        InitializeComponent();
        _onResponded = onResponded;

        FromText.Text = call.FromName;
        TitleText.Text = call.MessageTitle;
        BodyText.Text = call.MessageBody;
        var bg = BrushFromHex(call.BackgroundHex, "#FFFFFF");
        CardBorder.Background = bg;
        ApplyTextContrast(bg);

        foreach (var option in call.Responses)
        {
            var btn = new WpfButton
            {
                Content = option.Label,
                MinWidth = 160,
                Height = 48,
                Margin = new Thickness(8),
                FontSize = 16,
                FontWeight = FontWeights.SemiBold,
                Foreground = WpfBrushes.White,
                BorderThickness = new Thickness(0),
                Cursor = WpfCursors.Hand,
                Background = BrushFromHex(option.ColorHex, "#2A9D8F"),
                Tag = option.Label
            };
            btn.Click += Response_Click;
            ResponsesPanel.Children.Add(btn);
        }

        Loaded += (_, _) => PlaceOnScreen(screen);
    }

    private void PlaceOnScreen(Forms.Screen screen)
    {
        WindowStartupLocation = WindowStartupLocation.Manual;
        WindowState = WindowState.Normal;
        Show();

        var area = screen.WorkingArea;
        var source = PresentationSource.FromVisual(this);
        var fromDevice = source?.CompositionTarget?.TransformFromDevice
            ?? Matrix.Identity;
        var topLeft = fromDevice.Transform(new System.Windows.Point(area.Left, area.Top));
        var bottomRight = fromDevice.Transform(new System.Windows.Point(area.Right, area.Bottom));

        Left = topLeft.X;
        Top = topLeft.Y;
        Width = Math.Max(320, bottomRight.X - topLeft.X);
        Height = Math.Max(240, bottomRight.Y - topLeft.Y);
        Topmost = true;
        Activate();
    }

    private void Response_Click(object sender, RoutedEventArgs e)
    {
        if (_responded) return;
        _responded = true;
        var label = (sender as FrameworkElement)?.Tag as string ?? "Recebido";
        _onResponded(label);
    }

    private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        // responses must be explicit via buttons
    }

    private void ApplyTextContrast(SolidColorBrush background)
    {
        var c = background.Color;
        var light = (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0 > 0.55;
        var primary = BrushFromHex(light ? "#1A2332" : "#F2F5F9", "#1A2332");
        var muted = BrushFromHex(light ? "#5B6B7C" : "#D0D9E6", "#5B6B7C");
        CaptionText.Foreground = muted;
        FromText.Foreground = primary;
        TitleText.Foreground = primary;
        BodyText.Foreground = primary;
    }

    private static SolidColorBrush BrushFromHex(string? hex, string fallback)
    {
        try
        {
            return (SolidColorBrush)new BrushConverter().ConvertFromString(
                string.IsNullOrWhiteSpace(hex) ? fallback : hex)!;
        }
        catch
        {
            return (SolidColorBrush)new BrushConverter().ConvertFromString(fallback)!;
        }
    }
}
