using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Instanslator.Core.Packs;
using Microsoft.Win32;

namespace Instanslator.App;

/// <summary>
/// Lists the installed language packs, removes the ones the user picks (several at once with Ctrl or Shift), and moves them to another folder.
/// Built-in Windows OCR is listed too, but cannot be removed.
/// </summary>
internal sealed class PacksWindow : Window
{
    private bool _moving;

    /// <param name="packs">The current pack store; it changes when the folder does.</param>
    /// <param name="changeFolder">Switches to a folder, moving the packs when asked; null when the folder can't be changed.</param>
    public PacksWindow(
        Func<PackStore> packs,
        IReadOnlyList<LanguageOption> builtInOcr,
        Action<IReadOnlyList<string>> remove,
        Func<string, bool, IProgress<double>, Task>? changeFolder)
    {
        Title = "Language packs";
        // Fixed width; only the height can change, so a long list can be seen whole.
        Width = MinWidth = MaxWidth = 460;
        Height = 400;
        MinHeight = 300;
        MaxHeight = 720;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 14;

        var list = new ListBox { Margin = new Thickness(12, 12, 12, 0), SelectionMode = SelectionMode.Extended };
        var removeButton = new Button { Content = "Remove", Padding = new Thickness(16, 4, 16, 4), Margin = new Thickness(8, 12, 12, 12), IsEnabled = false };
        var changeButton = new Button
        {
            Content = "Change…",
            Padding = new Thickness(12, 4, 12, 4),
            Margin = new Thickness(8, 12, 0, 12),
            IsEnabled = changeFolder is not null,
            ToolTip = changeFolder is null ? "Set by the INSTANSLATOR_MODELS environment variable" : "Keep the packs in another folder",
        };
        ToolTipService.SetShowOnDisabled(changeButton, true);
        var where = new TextBlock
        {
            Foreground = Brushes.DimGray,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
        };

        void Refresh()
        {
            var store = packs();
            where.Text = $"Stored in {store.ModelsRoot}";
            var installed = store.ListInstalled();
            list.Items.Clear();
            AddSection("Translation models", installed.Where(p => p.Pack.StartsWith("translation/", StringComparison.Ordinal)).Select(Describe));
            AddSection("OCR data", installed.Where(p => !p.Pack.StartsWith("translation/", StringComparison.Ordinal)).Select(Describe));
            AddSection("Built into Windows", builtInOcr.Select(l => new Item(null, $"{l.Name} OCR")));
        }

        void AddSection(string title, IEnumerable<Item> items)
        {
            var section = items.ToList();
            if (section.Count == 0)
            {
                return;
            }

            // A header with a line under it; disabled, so it can't be selected.
            list.Items.Add(new ListBoxItem
            {
                Content = title.ToUpperInvariant(),
                IsEnabled = false,
                Focusable = false,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.DimGray,
                BorderBrush = Brushes.LightGray,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Margin = new Thickness(0, list.Items.Count == 0 ? 0 : 10, 0, 2),
            });
            foreach (var item in section)
            {
                list.Items.Add(item);
            }
        }

        List<Item> Selected() => [.. list.SelectedItems.OfType<Item>().Where(i => i.Pack is not null)];
        list.SelectionChanged += (_, _) => removeButton.IsEnabled = Selected().Count > 0;
        removeButton.Click += (_, _) =>
        {
            var selected = Selected();
            var what = selected.Count == 1 ? $"the {selected[0].Label}" : $"these {selected.Count} packs:\n\n{string.Join("\n", selected.Select(i => i.Label))}";
            if (selected.Count == 0 ||
                MessageBox.Show(this, $"Remove {what}\n\nYou can download them again later.", "Remove language packs",
                    MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
            {
                return;
            }

            try
            {
                remove([.. selected.Select(i => i.Pack!)]);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(this, ex.Message, "Remove language packs", MessageBoxButton.OK, MessageBoxImage.Warning);
            }

            Refresh();
        };

        changeButton.Click += async (_, _) =>
        {
            var current = packs().ModelsRoot;
            var dialog = new OpenFolderDialog { Title = "Choose where to keep language packs", InitialDirectory = current };
            if (changeFolder is null || dialog.ShowDialog(this) != true)
            {
                return;
            }

            var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dialog.FolderName));
            if (string.Equals(folder, Path.TrimEndingDirectorySeparator(current), StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            bool move = !ModelsFolder.IsEmpty(current);
            if (move && !ModelsFolder.IsEmpty(folder))
            {
                if (MessageBox.Show(this, $"{folder} already has files in it.\n\nUse it as it is? The packs in {current} stay where they are.",
                        "Change folder", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
                {
                    return;
                }

                move = false;
            }
            else if (move && MessageBox.Show(this, $"Move all packs ({ModelsFolder.SizeOf(current) / (1024 * 1024)} MB) from\n{current}\nto\n{folder}?",
                         "Change folder", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
            {
                return;
            }

            _moving = true;
            list.IsEnabled = removeButton.IsEnabled = changeButton.IsEnabled = false;
            where.Text = "Moving packs…";
            try
            {
                await changeFolder(folder, move, new Progress<double>(p => where.Text = $"Moving packs… {p:P0}"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(this, $"Could not move the packs: {ex.Message}", "Change folder", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                _moving = false;
                list.IsEnabled = changeButton.IsEnabled = true;
                Refresh();
            }
        };

        // The app is half switched over while packs move; closing now would let it use a folder in flux.
        Closing += (_, e) => e.Cancel = _moving;

        var bottom = new DockPanel();
        DockPanel.SetDock(removeButton, Dock.Right);
        DockPanel.SetDock(changeButton, Dock.Right);
        bottom.Children.Add(removeButton);
        bottom.Children.Add(changeButton);
        bottom.Children.Add(where);

        var root = new DockPanel();
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(bottom);
        root.Children.Add(list);
        Content = root;
        Refresh();
    }

    private static Item Describe(InstalledPack pack) =>
        new(pack.Pack, $"{AppServices.DescribePack(pack.Pack)} · {Math.Max(1, pack.Size / (1024 * 1024))} MB");

    private sealed record Item(string? Pack, string Label)
    {
        public override string ToString() => Label;
    }
}
