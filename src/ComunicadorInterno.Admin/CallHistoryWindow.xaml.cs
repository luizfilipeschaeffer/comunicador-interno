using System.Windows;
using ComunicadorInterno.Shared;

namespace ComunicadorInterno.Admin;

public partial class CallHistoryWindow : Window
{
    public CallHistoryWindow(string personName, IReadOnlyList<CallHistoryItemDto> items)
    {
        InitializeComponent();
        TitleText.Text = personName;

        var rows = items.Select(CallHistoryRowVm.From).ToList();
        HistoryList.ItemsSource = rows;
        EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}

public sealed class CallHistoryRowVm
{
    public required string Title { get; init; }
    public required string SentAtLabel { get; init; }
    public required string ResponseLabel { get; init; }
    public required string MetaLabel { get; init; }

    public static CallHistoryRowVm From(CallHistoryItemDto item)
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

        var metaParts = new List<string>
        {
            $"Enviada em {CallFormat.LocalDateTime(item.SentAt)}"
        };
        if (item.SeenAt is not null)
            metaParts.Add($"Respondida em {CallFormat.LocalDateTime(item.SeenAt.Value)}");
        if (duration is not null)
            metaParts.Add($"Tempo de resposta: {duration}");

        return new CallHistoryRowVm
        {
            Title = item.MessageTitle,
            SentAtLabel = CallFormat.LocalShort(item.SentAt),
            ResponseLabel = responseLabel,
            MetaLabel = string.Join("  ·  ", metaParts)
        };
    }
}
