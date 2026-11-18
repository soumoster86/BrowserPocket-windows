using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace BrowsePocket.App;

/// <summary>The list of downloads, shared by the toolbar's downloads panel and the library.</summary>
public sealed partial class DownloadsList : UserControl
{
    public DownloadsList()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            Engine.Downloads.EnsureLoaded();
            List.ItemsSource = Engine.Downloads.Items;
            UpdateEmpty();
            Engine.Downloads.Items.CollectionChanged += OnChanged;
        };
        Unloaded += (_, _) => Engine.Downloads.Items.CollectionChanged -= OnChanged;
    }

    public BrowserWindow? Owner { get; set; }

    private void OnChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => UpdateEmpty();

    private void UpdateEmpty() => Empty.Visibility = Engine.Downloads.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    private static DownloadItem Item(object sender) => (DownloadItem)((FrameworkElement)sender).Tag;

    private void OnItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is DownloadItem item) DownloadCenter.Open(item);
    }

    private void OnPause(object sender, RoutedEventArgs e) => Engine.Downloads.PauseOrResume(Item(sender));
    private void OnCancel(object sender, RoutedEventArgs e) => Engine.Downloads.Cancel(Item(sender));
    private void OnShowInFolder(object sender, RoutedEventArgs e) => DownloadCenter.ShowInFolder(Item(sender));
    private void OnRemove(object sender, RoutedEventArgs e) => Engine.Downloads.Remove(Item(sender));
}
