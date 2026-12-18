using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using Instanslator.Core.Imaging;
using Instanslator.Windows;

namespace Instanslator.App;

/// <summary>
/// Lets the user drag a rectangle over a frozen screenshot, like the Snipping Tool: one
/// full-screen window per monitor, each showing its part of the capture, dimmed outside the
/// selection.
/// </summary>
internal static class SnipOverlay
{
    /// <returns>The selection in virtual-screen pixels, or null when cancelled (Esc, right click).</returns>
    public static Task<PixelRect?> SelectAsync(ScreenCapture capture)
    {
        var result = new TaskCompletionSource<PixelRect?>();
        var windows = new List<SnipWindow>();

        void Finish(PixelRect? selection)
        {
            if (result.TrySetResult(selection))
            {
                foreach (var window in windows)
                {
                    window.Close();
                }
            }
        }

        foreach (var monitor in Screen.GetMonitors())
        {
            var window = new SnipWindow(capture, monitor);
            window.Completed += Finish;
            windows.Add(window);
        }

        foreach (var window in windows)
        {
            window.Show();
        }

        // Focus the window under the mouse so Esc works without a click first.
        var (x, y) = Screen.CursorPosition;
        (windows.FirstOrDefault(w => w.Contains(x, y)) ?? windows.FirstOrDefault())?.Activate();
        return result.Task;
    }

    private sealed class SnipWindow : Window
    {
        private const double MinimumSelection = 4; // pixels; smaller drags are treated as clicks

        private readonly MonitorInfo _monitor;
        private readonly Grid _root = new();
        private readonly RectangleGeometry _hole = new();
        private readonly Rectangle _border = new()
        {
            Stroke = new SolidColorBrush(Color.FromRgb(0x3B, 0x9C, 0xFF)),
            StrokeThickness = 1.5,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
        };

        private Point? _start;

        public SnipWindow(ScreenCapture capture, MonitorInfo monitor)
        {
            _monitor = monitor;

            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            Background = Brushes.Black;
            Cursor = Cursors.Cross;
            Width = 100;  // replaced by maximizing on the monitor
            Height = 100;
            Title = "Instanslator snip";

            var image = new Image
            {
                Source = Bitmaps.ToBitmapSource(capture.Crop(monitor.Bounds)),
                Stretch = Stretch.Fill,
            };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);

            // Dim everything except the selection: the whole area minus the hole (even-odd fill).
            var whole = new RectangleGeometry();
            var dim = new Path
            {
                Fill = new SolidColorBrush(Color.FromArgb(0x80, 0, 0, 0)),
                Data = new GeometryGroup { FillRule = FillRule.EvenOdd, Children = { whole, _hole } },
                IsHitTestVisible = false,
            };
            _root.SizeChanged += (_, _) => whole.Rect = new Rect(_root.RenderSize);

            var hint = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xC0, 0x20, 0x20, 0x20)),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(14, 8, 14, 8),
                Margin = new Thickness(0, 24, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                IsHitTestVisible = false,
                Child = new TextBlock
                {
                    Text = "Drag around the text to translate  ·  Esc to cancel",
                    Foreground = Brushes.White,
                    FontSize = 14,
                },
            };

            _root.Children.Add(image);
            _root.Children.Add(dim);
            _root.Children.Add(_border);
            _root.Children.Add(hint);
            _root.Background = Brushes.Transparent; // hit-testable everywhere
            Content = _root;

            SourceInitialized += (_, _) =>
            {
                // Place the window inside its monitor, then maximize there: borderless + maximized
                // covers the whole monitor (taskbar included) at that monitor's DPI.
                var hwnd = new WindowInteropHelper(this).Handle;
                WindowPosition.MoveTo(hwnd, monitor.Bounds.X + 8, monitor.Bounds.Y + 8);
                WindowState = WindowState.Maximized;
            };

            _root.MouseLeftButtonDown += OnMouseDown;
            _root.MouseMove += OnMouseMove;
            _root.MouseLeftButtonUp += OnMouseUp;
            MouseRightButtonUp += (_, _) => Completed?.Invoke(null);
            KeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    Completed?.Invoke(null);
                }
            };
        }

        public event Action<PixelRect?>? Completed;

        public bool Contains(int x, int y) =>
            x >= _monitor.Bounds.X && x < _monitor.Bounds.Right && y >= _monitor.Bounds.Y && y < _monitor.Bounds.Bottom;

        private void OnMouseDown(object sender, MouseButtonEventArgs e)
        {
            _start = e.GetPosition(_root);
            _root.CaptureMouse();
            UpdateSelection(_start.Value);
        }

        private void OnMouseMove(object sender, MouseEventArgs e)
        {
            if (_start is not null)
            {
                UpdateSelection(e.GetPosition(_root));
            }
        }

        private void OnMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (_start is not { } start)
            {
                return;
            }

            _start = null;
            _root.ReleaseMouseCapture();
            var selection = ToVirtualPixels(new Rect(start, e.GetPosition(_root)));
            if (selection.Width < MinimumSelection || selection.Height < MinimumSelection)
            {
                UpdateSelection(null);
                return;
            }

            Completed?.Invoke(selection);
        }

        private void UpdateSelection(Point current) => UpdateSelection(new Rect(_start ?? current, current));

        private void UpdateSelection(Rect? rect)
        {
            _hole.Rect = rect ?? Rect.Empty;
            _border.Visibility = rect is null ? Visibility.Collapsed : Visibility.Visible;
            if (rect is { } r)
            {
                _border.Margin = new Thickness(r.X, r.Y, 0, 0);
                _border.Width = r.Width;
                _border.Height = r.Height;
            }
        }

        /// <summary>
        /// Device-independent units in this window → physical virtual-screen pixels. The window
        /// exactly covers the monitor, so the ratio of sizes is the scale whatever the DPI.
        /// </summary>
        private PixelRect ToVirtualPixels(Rect rect)
        {
            var m = _monitor.Bounds;
            double sx = m.Width / Math.Max(1, _root.ActualWidth);
            double sy = m.Height / Math.Max(1, _root.ActualHeight);
            return PixelRect.FromEdges(
                Math.Clamp(m.X + (int)Math.Floor(rect.Left * sx), m.X, m.Right),
                Math.Clamp(m.Y + (int)Math.Floor(rect.Top * sy), m.Y, m.Bottom),
                Math.Clamp(m.X + (int)Math.Ceiling(rect.Right * sx), m.X, m.Right),
                Math.Clamp(m.Y + (int)Math.Ceiling(rect.Bottom * sy), m.Y, m.Bottom));
        }
    }
}
