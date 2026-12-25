using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Instanslator.Core.Imaging;
using Instanslator.Core.Ocr;
using Instanslator.Core.Packs;
using Instanslator.Core.Text;
using Instanslator.Core.Translation;
using Instanslator.Windows;

namespace Instanslator.App;

public partial class MainWindow : Window
{
    private const int SnipHotKeyId = 1;
    private const uint VirtualKeyT = 0x54;
    private const string BlockSeparator = "\n\n";

    private static readonly HttpClient Http = new();

    private PackStore _packs;
    private readonly DispatcherTimer _copiedTimer = new() { Interval = TimeSpan.FromSeconds(1.5) };
    private AppServices _services;
    private PackIndex? _index;
    private bool _fetchingIndex;
    private CancellationTokenSource? _download;
    private HotKey? _hotKey;
    private bool _busy;
    private bool _updatingPickers;
    private CancellationTokenSource? _warmUp;

    public MainWindow()
    {
        _services = AppServices.Create();
        _packs = new PackStore(Http, _services.ModelsRoot);
        InitializeComponent();

        _copiedTimer.Tick += (_, _) =>
        {
            _copiedTimer.Stop();
            SourceCopied.Visibility = TargetCopied.Visibility = Visibility.Hidden;
        };

        SourceBox.ItemsSource = AppServices.Languages;
        SelectPair(FirstReadyPair() ?? new LanguagePair("he", "en"));
        _ = FetchIndexAsync();

        SourceInitialized += (_, _) => RegisterHotKey();
        Closed += (_, _) =>
        {
            _hotKey?.Dispose();
            _warmUp?.Cancel();
            _download?.Cancel();
            _services.Dispose();
        };
    }

    private LanguagePair? SelectedPair =>
        SourceBox.SelectedItem is LanguageOption source && TargetBox.SelectedItem is LanguageOption target
            ? new LanguagePair(source.Code, target.Code)
            : null;

    private static string PairName(LanguagePair pair) => $"{LanguageOption.NameOf(pair.Source)} → {LanguageOption.NameOf(pair.Target)}";

    private static string Megabytes(long bytes) => $"{Math.Max(1, (bytes + 512 * 1024) / (1024 * 1024))} MB";

    private bool IsReady(LanguagePair pair) => _services.PlanFor(pair, null).IsReady;

    private LanguagePair? FirstReadyPair() =>
        (from source in AppServices.Languages
         from target in AppServices.Languages
         where source != target
         let pair = new LanguagePair(source.Code, target.Code)
         where IsReady(pair)
         select (LanguagePair?)pair).FirstOrDefault();

    // ── Language pickers ────────────────────────────────────────────────────────────────

    private void SelectPair(LanguagePair pair)
    {
        _updatingPickers = true;
        try
        {
            SourceBox.SelectedItem = AppServices.Languages.FirstOrDefault(l => l.Code == pair.Source);
            FillTargets(pair.Target);
        }
        finally
        {
            _updatingPickers = false;
        }

        OnPairSelected();
    }

    /// <summary>Lists every language but the source; keeps <paramref name="preferred"/>, else picks one that is ready.</summary>
    private void FillTargets(string? preferred)
    {
        if (SourceBox.SelectedItem is not LanguageOption source)
        {
            return;
        }

        List<LanguageOption> targets = [.. AppServices.Languages.Where(l => l != source)];
        TargetBox.ItemsSource = targets;
        TargetBox.SelectedItem = targets.FirstOrDefault(t => t.Code == preferred)
            ?? targets.FirstOrDefault(t => IsReady(new LanguagePair(source.Code, t.Code)))
            ?? targets.FirstOrDefault(t => t.Code == TranslationService.PivotLanguage)
            ?? targets[0];
    }

    private void OnSourceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingPickers)
        {
            return;
        }

        _updatingPickers = true;
        try
        {
            FillTargets((TargetBox.SelectedItem as LanguageOption)?.Code);
        }
        finally
        {
            _updatingPickers = false;
        }

        OnPairSelected();
    }

    private void OnTargetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updatingPickers)
        {
            OnPairSelected();
        }
    }

    private void OnSwapClick(object sender, RoutedEventArgs e)
    {
        if (SelectedPair is { } pair)
        {
            SelectPair(new LanguagePair(pair.Target, pair.Source));
        }
    }

    /// <summary>Gets the pair ready: loads it if installed, offers a download if it can be, or says why not.</summary>
    private void OnPairSelected(bool retryIndex = true)
    {
        if (SelectedPair is not { } pair)
        {
            return;
        }

        _warmUp?.Cancel();
        var plan = _services.PlanFor(pair, _index);
        SnipButton.IsEnabled = plan.IsReady;
        DownloadButton.Visibility = plan.Downloads.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        if (plan.IsReady)
        {
            _ = WarmUpAsync(pair);
        }
        else if (plan.Downloads.Count > 0)
        {
            var size = plan.Downloads.Sum(_index!.SizeOf);
            DownloadButton.Content = $"Download {Megabytes(size)}";
            ShowStatus($"{PairName(pair)} needs {string.Join(" and ", plan.Downloads.Select(AppServices.DescribePack))} ({Megabytes(size)}). Click Download to get it.");
        }
        else if (_index is null && (_fetchingIndex || retryIndex))
        {
            ShowStatus("Checking which language packs can be downloaded…");
            _ = FetchIndexAsync();
        }
        else
        {
            ShowStatus($"{PairName(pair)}: {plan.Problem}", error: true);
        }
    }

    private async Task FetchIndexAsync()
    {
        if (_fetchingIndex)
        {
            return;
        }

        _fetchingIndex = true;
        try
        {
            _index = await _packs.GetIndexAsync();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            // Offline: installed pairs still work; the others say the repository can't be reached.
        }
        finally
        {
            _fetchingIndex = false;
        }

        if (SelectedPair is { } pair && !IsReady(pair) && _download is null)
        {
            OnPairSelected(retryIndex: false);
        }
    }

    private async void OnDownloadClick(object sender, RoutedEventArgs e)
    {
        if (_download is not null)
        {
            _download.Cancel();
            return;
        }

        if (SelectedPair is not { } pair || _index is not { } index)
        {
            return;
        }

        var downloads = _services.PlanFor(pair, index).Downloads;
        long total = Math.Max(1, downloads.Sum(index.SizeOf)), done = 0;
        string? error = null;
        _download = new CancellationTokenSource();
        SetControlsEnabled(false);
        DownloadButton.Content = "Cancel";
        try
        {
            foreach (var pack in downloads)
            {
                long before = done, size = index.SizeOf(pack);
                ShowStatus($"Downloading {AppServices.DescribePack(pack)} ({Megabytes(size)})…");
                var progress = new Progress<double>(p => DownloadButton.Content = $"Cancel · {(before + p * size) / total:P0}");
                await _packs.InstallAsync(index, pack, progress, _download.Token);
                done += size;
            }
        }
        catch (OperationCanceledException)
        {
            error = "Download cancelled.";
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            error = $"Download failed: {ex.Message}";
        }
        finally
        {
            _download.Dispose();
            _download = null;
            SetControlsEnabled(true);
        }

        if (done > 0)
        {
            Reload();
        }

        OnPairSelected();
        if (error is not null)
        {
            ShowStatus(error, error: true);
        }
    }

    private void OnPacksClick(object sender, RoutedEventArgs e)
    {
        _busy = true; // no snipping while packs may be removed
        try
        {
            new PacksWindow(
                () => _packs,
                _services.BuiltInOcrLanguages,
                RemovePacks,
                AppServices.ModelsRootFromEnvironment ? null : ChangeModelsFolderAsync) { Owner = this }.ShowDialog();
        }
        finally
        {
            _busy = false;
        }

        OnPairSelected();
    }

    private void RemovePacks(IReadOnlyList<string> packs)
    {
        // Unload everything first, so no model or OCR data file is still open.
        _warmUp?.Cancel();
        _services.Dispose();
        var failed = new List<string>();
        try
        {
            foreach (var pack in packs)
            {
                try
                {
                    _packs.Remove(pack);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    failed.Add($"{AppServices.DescribePack(pack)}: {ex.Message}");
                }
            }
        }
        finally
        {
            _services = AppServices.Create();
        }

        if (failed.Count > 0)
        {
            throw new IOException($"Could not remove:\n{string.Join("\n", failed)}");
        }
    }

    /// <summary>Points the app at another models folder, moving the packs there first when <paramref name="move"/> is set.</summary>
    private async Task ChangeModelsFolderAsync(string folder, bool move, IProgress<double> progress)
    {
        var current = _services.ModelsRoot;
        _warmUp?.Cancel();
        _services.Dispose(); // nothing may hold a model file open while it moves
        try
        {
            if (move)
            {
                await ModelsFolder.MoveContentsAsync(current, folder, progress);
            }

            new AppSettings(folder).Save();
        }
        finally
        {
            _services = AppServices.Create();
            _packs = new PackStore(Http, _services.ModelsRoot);
        }
    }

    /// <summary>Starts over with what is installed now. Loaded models are dropped and load again on use.</summary>
    private void Reload()
    {
        _warmUp?.Cancel();
        _services.Dispose();
        _services = AppServices.Create();
    }

    private void SetControlsEnabled(bool enabled)
    {
        SourceBox.IsEnabled = TargetBox.IsEnabled = SwapButton.IsEnabled = PacksButton.IsEnabled = enabled;
        if (!enabled)
        {
            SnipButton.IsEnabled = false;
        }
    }

    private async Task WarmUpAsync(LanguagePair pair)
    {
        _warmUp?.Cancel();
        _warmUp = new CancellationTokenSource();
        var token = _warmUp.Token;
        var services = _services;
        ShowStatus($"Loading {PairName(pair)}…");
        try
        {
            await services.WarmUpAsync(pair, token);
            if (!token.IsCancellationRequested)
            {
                ShowStatus($"Ready: {PairName(pair)}.");
            }
        }
        catch (Exception ex)
        {
            // Cancelled, or the services were replaced under it: nothing to report.
            if (!token.IsCancellationRequested)
            {
                ShowStatus($"Could not load {PairName(pair)}: {ex.Message}", error: true);
            }
        }
    }
    // ── Snipping ────────────────────────────────────────────────────────────────────────

    private void RegisterHotKey()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(hwnd).AddHook(WndProc);
        try
        {
            _hotKey = new HotKey(hwnd, SnipHotKeyId, HotKeyModifiers.Control | HotKeyModifiers.Alt, VirtualKeyT);
        }
        catch (Win32Exception)
        {
            SnipButton.ToolTip = "Snip a region of the screen (Ctrl+Alt+T is taken by another app)";
            ShowStatus("Ctrl+Alt+T is used by another app; use the Snip button.", error: true);
        }
    }

    private nint WndProc(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == HotKey.Message && wParam == SnipHotKeyId)
        {
            handled = true;
            _ = SnipAsync();
        }

        return 0;
    }

    private void OnSnipClick(object sender, RoutedEventArgs e) => _ = SnipAsync();

    private async Task SnipAsync()
    {
        if (_busy || !SnipButton.IsEnabled || SelectedPair is not { } pair)
        {
            return;
        }

        _busy = true;
        try
        {
            // Get this window out of the picture before freezing the screen.
            bool wasVisible = IsVisible && WindowState != WindowState.Minimized;
            if (wasVisible)
            {
                Hide();
                await Task.Delay(200); // let the desktop repaint without us
            }

            var capture = Screen.CaptureAll();
            var selection = await SnipOverlay.SelectAsync(capture);

            Show();
            if (WindowState == WindowState.Minimized)
            {
                WindowState = WindowState.Normal;
            }

            Activate();
            if (selection is { } rect)
            {
                await TranslateAsync(capture.Crop(rect), pair);
            }
        }
        catch (Exception ex)
        {
            Show();
            ShowStatus($"Snip failed: {ex.Message}", error: true);
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task TranslateAsync(PixelImage image, LanguagePair pair)
    {
        ShowStatus($"Reading {image.Width}×{image.Height} px…");

        try
        {
            var result = await _services.Pipeline.TranslateAsync(image, pair);

            EmptyHint.Visibility = Visibility.Collapsed;
            Results.Visibility = Visibility.Visible;
            SourceTitle.Text = $"DETECTED TEXT · {LanguageOption.NameOf(pair.Source).ToUpperInvariant()}";
            TargetTitle.Text = $"TRANSLATION · {LanguageOption.NameOf(pair.Target).ToUpperInvariant()}";
            SourceText.FlowDirection = Direction(pair.Source);
            TargetText.FlowDirection = Direction(pair.Target);
            SourceText.Text = string.Join(BlockSeparator, result.Blocks.Select(b => b.Block.Text));
            TargetText.Text = string.Join(BlockSeparator, result.Blocks.Select(b => b.Translation.Text));
            if (result.Blocks.Count == 0)
            {
                SourceText.Text = "(no text found)";
                TargetText.Text = "";
            }

            ShowStatus(result.Blocks.Count == 0
                ? $"No text found ({result.Ocr.EngineId}, {result.Ocr.Elapsed.TotalMilliseconds:F0} ms)."
                : $"{result.Blocks.Count} block(s) · OCR {result.Ocr.Elapsed.TotalMilliseconds:F0} ms ({result.Ocr.EngineId}) · " +
                  $"translation {result.TranslationTime.TotalMilliseconds:F0} ms · total {result.TotalTime.TotalMilliseconds:F0} ms");
        }
        catch (Exception ex) when (ex is OcrNotAvailableException or TranslatorNotFoundException)
        {
            ShowStatus(ex.Message, error: true);
        }
    }

    // ── Copying ─────────────────────────────────────────────────────────────────────────

    private void OnPanelClick(object sender, MouseButtonEventArgs e)
    {
        var (text, label) = sender == SourcePanel ? (SourceText.Text, SourceCopied) : (TargetText.Text, TargetCopied);
        if (string.IsNullOrWhiteSpace(text) || text == "(no text found)")
        {
            return;
        }

        try
        {
            Clipboard.SetText(text.Replace("\n", Environment.NewLine, StringComparison.Ordinal));
        }
        catch (COMException)
        {
            return; // another app holds the clipboard; a second click will work
        }

        SourceCopied.Visibility = TargetCopied.Visibility = Visibility.Hidden;
        label.Visibility = Visibility.Visible;
        _copiedTimer.Stop();
        _copiedTimer.Start();
    }

    private void ShowStatus(string message, bool error = false)
    {
        StatusText.Text = message;
        StatusText.Foreground = error ? System.Windows.Media.Brushes.Firebrick : System.Windows.Media.Brushes.DimGray;
    }

    private static FlowDirection Direction(string language) =>
        LanguageInfo.IsRightToLeft(language) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
}
