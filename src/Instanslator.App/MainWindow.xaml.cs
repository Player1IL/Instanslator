using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Instanslator.Core.Imaging;
using Instanslator.Core.Ocr;
using Instanslator.Core.Text;
using Instanslator.Core.Translation;
using Instanslator.Windows;

namespace Instanslator.App;

public partial class MainWindow : Window
{
    private const int SnipHotKeyId = 1;
    private const uint VirtualKeyT = 0x54;
    private const string BlockSeparator = "\n\n";

    private readonly AppServices _services;
    private readonly DispatcherTimer _copiedTimer = new() { Interval = TimeSpan.FromSeconds(1.5) };
    private HotKey? _hotKey;
    private bool _busy;
    private bool _updatingPickers;
    private CancellationTokenSource? _warmUp;

    public MainWindow(AppServices services)
    {
        _services = services;
        InitializeComponent();

        _copiedTimer.Tick += (_, _) =>
        {
            _copiedTimer.Stop();
            SourceCopied.Visibility = TargetCopied.Visibility = Visibility.Hidden;
        };

        SourceBox.ItemsSource = services.Sources;
        if (services.Pairs.Count > 0)
        {
            SelectPair(services.Pairs[0]);
        }
        else
        {
            SnipButton.IsEnabled = SwapButton.IsEnabled = false;
            ShowStatus(services.Problems.FirstOrDefault()
                ?? "No language pair is ready: export translation models and get OCR data (see README).", error: true);
        }

        SourceInitialized += (_, _) => RegisterHotKey();
        Closed += (_, _) =>
        {
            _hotKey?.Dispose();
            _warmUp?.Cancel();
        };
    }

    private LanguagePair? SelectedPair =>
        SourceBox.SelectedItem is LanguageOption source && TargetBox.SelectedItem is LanguageOption target
            ? new LanguagePair(source.Code, target.Code)
            : null;

    // ── Language pickers ────────────────────────────────────────────────────────────────

    private void SelectPair(LanguagePair pair)
    {
        _updatingPickers = true;
        try
        {
            SourceBox.SelectedItem = ((IEnumerable<LanguageOption>)SourceBox.ItemsSource).FirstOrDefault(l => l.Code == pair.Source);
            FillTargets(pair.Target);
        }
        finally
        {
            _updatingPickers = false;
        }

        OnPairSelected();
    }

    /// <summary>Lists the selected source's targets, keeping <paramref name="preferred"/> when it is one of them.</summary>
    private void FillTargets(string? preferred)
    {
        var targets = SourceBox.SelectedItem is LanguageOption source ? _services.TargetsFor(source.Code) : [];
        TargetBox.ItemsSource = targets;
        TargetBox.SelectedItem = targets.FirstOrDefault(t => t.Code == preferred) ?? targets.FirstOrDefault();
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

    private void OnPairSelected()
    {
        if (SelectedPair is not { } pair)
        {
            return;
        }

        var reverse = new LanguagePair(pair.Target, pair.Source);
        SwapButton.IsEnabled = _services.Pairs.Contains(reverse);
        SwapButton.ToolTip = SwapButton.IsEnabled
            ? $"Swap: {LanguageOption.NameOf(reverse.Source)} → {LanguageOption.NameOf(reverse.Target)}"
            : $"Can't swap yet: {_services.WhyUnavailable(reverse)}";

        _ = WarmUpAsync(pair);
    }

    private async Task WarmUpAsync(LanguagePair pair)
    {
        _warmUp?.Cancel();
        _warmUp = new CancellationTokenSource();
        var token = _warmUp.Token;
        var name = $"{LanguageOption.NameOf(pair.Source)} → {LanguageOption.NameOf(pair.Target)}";
        ShowStatus($"Loading {name}…");
        try
        {
            await _services.WarmUpAsync(pair, token);
            if (!token.IsCancellationRequested)
            {
                ShowStatus($"Ready: {name}.");
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ShowStatus($"Could not load {name}: {ex.Message}", error: true);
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
        if (_busy || SelectedPair is not { } pair)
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
