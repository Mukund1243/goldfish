using System.Windows;
using System.Windows.Threading;
using ContextLayer.Capture;
using ContextLayer.Storage;

namespace ContextLayer.UI;

public partial class MemoryWindow : Window
{
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(5) };

    public MemoryWindow()
    {
        InitializeComponent();
        PathText.Text = "Stored at: " + Db.DbPath;
        ExclusionsText.Text =
            "Never captured — apps: " + string.Join(", ", Exclusions.Apps) +
            "  ·  domains: " + string.Join(", ", Exclusions.Domains) +
            "  ·  titles: " + string.Join(", ", Exclusions.Titles);
        _timer.Tick += (_, _) => Refresh();
        Loaded += (_, _) => { Refresh(); _timer.Start(); };
        Closed += (_, _) => _timer.Stop();
    }

    void Refresh()
    {
        try
        {
            using var conn = Db.Open();
            var rows = SnapshotRepo.MemoryList(conn).Select(r => new
            {
                r.App,
                Title = r.WindowTitle,
                Chars = r.Length,
                Count = r.SightingCount,
                When = DateTimeOffset.FromUnixTimeSeconds(r.LastSeenAt).LocalDateTime.ToString("HH:mm:ss")
            }).ToList();
            Rows.ItemsSource = rows;
        }
        catch (Exception ex) { PathText.Text = "Refresh error: " + ex.Message; }
    }

    void DeleteButton_Click(object sender, RoutedEventArgs e)
    {
        var ok = MessageBox.Show(this,
            "Permanently delete all captured snapshots, events, and assist history? This cannot be undone.",
            "Delete all data", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (ok != MessageBoxResult.Yes) return;

        try
        {
            using (var conn = Db.Open()) SnapshotRepo.DeleteAll(conn);
            App.NotifyDeleted();
            Refresh();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Delete failed: " + ex.Message, "Error",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
