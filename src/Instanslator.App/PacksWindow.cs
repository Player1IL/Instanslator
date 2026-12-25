using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Instanslator.Core.Packs;

namespace Instanslator.App;

/// <summary>Lists the installed language packs and removes the ones the user picks. Built-in Windows OCR is listed too, but cannot be removed.</summary>
internal sealed class PacksWindow : Window
{
    public PacksWindow(PackStore packs, IReadOnlyList<LanguageOption> builtInOcr, Action<string> remove)
    {
        Title = "Language packs";
        Width = 460;
        Height = 380;
        MinWidth = 320;
        MinHeight = 220;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 14;

        var list = new ListBox { Margin = new Thickness(12, 12, 12, 0) };
        var removeButton = new Button { Content = "Remove", Padding = new Thickness(16, 4, 16, 4), Margin = new Thickness(12), IsEnabled = false };
        var where = new TextBlock
        {
            Text = $"Stored in {packs.ModelsRoot}",
            Foreground = Brushes.DimGray,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
        };

        void Refresh() => list.ItemsSource = packs.ListInstalled()
            .Select(p => new Item(p.Pack, $"{AppServices.DescribePack(p.Pack)} · {Math.Max(1, p.Size / (1024 * 1024))} MB"))
            .Concat(builtInOcr.Select(l => new Item(null, $"{l.Name} OCR · built into Windows")))
            .ToList();

        list.SelectionChanged += (_, _) => removeButton.IsEnabled = list.SelectedItem is Item { Pack: not null };
        removeButton.Click += (_, _) =>
        {
            if (list.SelectedItem is not Item { Pack: not null } item ||
                MessageBox.Show(this, $"Remove the {item.Label}?\n\nYou can download it again later.", "Remove language pack",
                    MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
            {
                return;
            }

            try
            {
                remove(item.Pack!);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(this, $"Could not remove it: {ex.Message}", "Remove language pack", MessageBoxButton.OK, MessageBoxImage.Warning);
            }

            Refresh();
        };

        var bottom = new DockPanel();
        DockPanel.SetDock(removeButton, Dock.Right);
        bottom.Children.Add(removeButton);
        bottom.Children.Add(where);

        var root = new DockPanel();
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(bottom);
        root.Children.Add(list);
        Content = root;
        Refresh();
    }

    private sealed record Item(string? Pack, string Label)
    {
        public override string ToString() => Label;
    }
}
