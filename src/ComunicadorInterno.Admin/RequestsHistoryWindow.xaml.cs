using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ComunicadorInterno.Shared;
using WpfBrushes = System.Windows.Media.Brushes;

namespace ComunicadorInterno.Admin;

public partial class RequestsHistoryWindow : Window
{
    private readonly Func<string, Task<IReadOnlyList<CallHistoryItemDto>>> _loader;
    private string _range = "day";

    public RequestsHistoryWindow(Func<string, Task<IReadOnlyList<CallHistoryItemDto>>> loader)
    {
        InitializeComponent();
        _loader = loader;
        Loaded += async (_, _) => await LoadAsync("day");
    }

    private async void Filter_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string range })
            return;
        await LoadAsync(range);
    }

    private async Task LoadAsync(string range)
    {
        _range = range;
        HighlightFilter();
        FilterHint.Text = "Carregando...";
        try
        {
            var items = await _loader(range);
            var rows = items.Select(SolicitationRowVm.From).ToList();
            HistoryList.ItemsSource = rows;
            EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            FilterHint.Text = range switch
            {
                "week" => $"Semana atual · {rows.Count} solicitação(ões)",
                "month" => $"Mês atual · {rows.Count} solicitação(ões)",
                _ => $"Hoje · {rows.Count} solicitação(ões)"
            };
        }
        catch (Exception ex)
        {
            HistoryList.ItemsSource = null;
            EmptyText.Visibility = Visibility.Collapsed;
            FilterHint.Text = "";
            System.Windows.MessageBox.Show(ex.Message, "Histórico de solicitações");
        }
    }

    private void HighlightFilter()
    {
        StyleInactive(BtnDay);
        StyleInactive(BtnWeek);
        StyleInactive(BtnMonth);
        var active = _range switch
        {
            "week" => BtnWeek,
            "month" => BtnMonth,
            _ => BtnDay
        };
        StyleActive(active);
    }

    private static void StyleActive(System.Windows.Controls.Button btn)
    {
        btn.Background = (System.Windows.Media.Brush)System.Windows.Application.Current.FindResource("AccentBrush");
        btn.Foreground = WpfBrushes.White;
        btn.BorderThickness = new Thickness(0);
    }

    private static void StyleInactive(System.Windows.Controls.Button btn)
    {
        btn.Background = (System.Windows.Media.Brush)System.Windows.Application.Current.FindResource("CardBrush");
        btn.Foreground = (System.Windows.Media.Brush)System.Windows.Application.Current.FindResource("TextBrush");
        btn.BorderThickness = new Thickness(0);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}

public sealed class SolicitationRowVm
{
    public required string Title { get; init; }
    public required string SentAtLabel { get; init; }
    public required string PeopleLabel { get; init; }
    public required string ResponseLabel { get; init; }
    public required string MetaLabel { get; init; }

    public static SolicitationRowVm From(CallHistoryItemDto item)
    {
        var duration = CallFormat.ResponseDuration(item.SentAt, item.SeenAt);
        string responseLabel;
        if (!string.IsNullOrWhiteSpace(item.ResponseText))
            responseLabel = $"Resposta: {item.ResponseText}";
        else if (item.SeenAt is not null)
            responseLabel = "Vista (sem texto)";
        else if (item.DeliveredAt is not null)
            responseLabel = "Entregue — aguardando resposta";
        else
            responseLabel = "Enviada — aguardando";

        var from = string.IsNullOrWhiteSpace(item.FromName) ? "?" : item.FromName!;
        var to = string.IsNullOrWhiteSpace(item.ToName) ? "?" : item.ToName!;

        var metaParts = new List<string>
        {
            $"Enviada em {CallFormat.LocalDateTime(item.SentAt)}"
        };
        if (item.SeenAt is not null)
            metaParts.Add($"Respondida em {CallFormat.LocalDateTime(item.SeenAt.Value)}");
        if (duration is not null)
            metaParts.Add($"Tempo: {duration}");

        return new SolicitationRowVm
        {
            Title = item.MessageTitle,
            SentAtLabel = CallFormat.LocalShort(item.SentAt),
            PeopleLabel = $"{from} → {to}",
            ResponseLabel = responseLabel,
            MetaLabel = string.Join("  ·  ", metaParts)
        };
    }
}
