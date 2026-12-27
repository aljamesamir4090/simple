// Copyright (c) 2026 AL JAME SAMIR. All rights reserved.
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Simple;

/// <summary>
/// Transparent live keymap inspector &amp; drag-to-edit overlay anchored pixel-perfectly to GameLoop's
/// inner PUBG render viewport. Exposes BOTH visible combat keys AND hidden GameLoop driving/smart
/// targets (&lt;DriveKey&gt;, &lt;SwitchOperation&gt;) right on top of the live game.
/// 100% Windows layered overlay — zero DLL injection, zero PUBG memory/file access.
/// </summary>
public sealed class LiveKeymapOverlayController : IDisposable
{
    private static readonly HashSet<string> GameLoopProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "GameLoopEmulator",
        "AndroidEmulatorEn",
        "AndroidEmulatorEx",
        "AndroidEmulator",
        "aow_exe",
        "GameLoop"
    };

    private const int GwlExStyle = -20;
    private const long WsExTransparent = 0x00000020L;
    private const long WsExToolWindow = 0x00000080L;
    private const long WsExNoActivate = 0x08000000L;
    private const int WmHotKey = 0x0312;
    private const int HotKeyToggleId = 0x51A8;
    private const uint VkF8 = 0x77;

    private readonly Window _canvasWindow;
    private readonly Window _toolbarWindow;
    private readonly Canvas _pinCanvas;
    private readonly Border _editFrame;
    private readonly TextBlock _toolbarStatusText;
    private readonly Button _filterAllBtn;
    private readonly Button _filterCombatBtn;
    private readonly Button _filterVehicleBtn;
    private readonly Button _filterUtilityBtn;
    private readonly Button _opacityBtn;
    private readonly Button _editModeBtn;
    private readonly Button _undoBtn;
    private readonly Button _saveBtn;
    private readonly DispatcherTimer _trackTimer;

    private string _presetName = "";
    private string _baseXml = "";
    private List<KeymapVisualPin> _pins = [];
    private Dictionary<string, (double X, double Y)> _originalCoords = [];
    private KeymapPinCategory? _categoryFilter; // null = All
    private bool _editMode;
    private bool _userPausedByHotkey;
    private bool _hotkeyRegistered;
    private double _pinOpacity = 0.92;
    private bool _disposed;
    private double _viewportW = 1280;
    private double _viewportH = 720;
    private double _lastLeft = double.NaN;
    private double _lastTop = double.NaN;

    private KeymapVisualPin? _draggingPin;
    private FrameworkElement? _draggingElement;
    private Point _dragStartMouse;
    private double _dragOrigX;
    private double _dragOrigY;

    public event Action<string, bool>? StatusReported;
    public event Action? OverlayClosed;

    public bool IsOpen => !_disposed;

    public LiveKeymapOverlayController()
    {
        _pinCanvas = new Canvas
        {
            Background = Brushes.Transparent,
            ClipToBounds = false
        };

        _editFrame = new Border
        {
            BorderBrush = new SolidColorBrush(Color.FromArgb(180, 79, 142, 247)),
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Child = _pinCanvas
        };

        _canvasWindow = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            Topmost = true,
            ShowInTaskbar = false,
            ShowActivated = false,
            ResizeMode = ResizeMode.NoResize,
            Title = "Simple Live Keymap Overlay",
            Content = _editFrame
        };
        _canvasWindow.SourceInitialized += (_, _) => ApplyCanvasWindowStyles();

        // Compact floating glass toolbar docked at top-center of PUBG viewport (always clickable!)
        _toolbarStatusText = new TextBlock
        {
            Text = "Live Keys",
            Foreground = new SolidColorBrush(Color.FromRgb(220, 228, 240)),
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 10, 0)
        };

        _filterAllBtn = CreateToolbarChip("All", () => SetFilter(null));
        _filterCombatBtn = CreateToolbarChip("Combat", () => SetFilter(KeymapPinCategory.Combat));
        _filterVehicleBtn = CreateToolbarChip("Hidden Vehicle", () => SetFilter(KeymapPinCategory.Vehicle));
        _filterUtilityBtn = CreateToolbarChip("Utility", () => SetFilter(KeymapPinCategory.Utility));
        _opacityBtn = CreateToolbarChip("92%", CycleOpacity);
        _editModeBtn = CreateToolbarChip("Drag Edit", ToggleEditMode);
        _undoBtn = CreateToolbarChip("Reset", ResetModifiedPins);
        _saveBtn = CreateToolbarChip("Save", SaveEdits);
        var closeBtn = CreateToolbarChip("×", Dispose);
        closeBtn.Padding = new Thickness(9, 4, 9, 4);

        var barStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        barStack.Children.Add(_toolbarStatusText);
        barStack.Children.Add(_filterAllBtn);
        barStack.Children.Add(_filterCombatBtn);
        barStack.Children.Add(_filterVehicleBtn);
        barStack.Children.Add(_filterUtilityBtn);
        barStack.Children.Add(new Border
        {
            Width = 1,
            Height = 16,
            Background = new SolidColorBrush(Color.FromArgb(80, 148, 163, 184)),
            Margin = new Thickness(6, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center
        });
        barStack.Children.Add(_opacityBtn);
        barStack.Children.Add(_editModeBtn);
        barStack.Children.Add(_undoBtn);
        barStack.Children.Add(_saveBtn);
        barStack.Children.Add(closeBtn);

        var barChrome = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(232, 16, 19, 25)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(190, 56, 65, 82)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(18),
            Padding = new Thickness(10, 5, 6, 5),
            Child = barStack,
            Effect = new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 16,
                ShadowDepth = 3,
                Opacity = 0.55
            }
        };

        _toolbarWindow = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            Topmost = true,
            ShowInTaskbar = false,
            ShowActivated = false,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            Title = "Simple Live Keymap Controls",
            Content = barChrome
        };
        _toolbarWindow.SourceInitialized += (_, _) => ApplyToolbarWindowStyles();

        _trackTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(80)
        };
        _trackTimer.Tick += (_, _) => SyncToGameLoopViewport();

        UpdateToolbarStyles();
    }

    public bool Start(out string message)
    {
        if (!GameLoopKeymapConverter.TryReadActiveBetaKeymapXml(out _presetName, out _baseXml, out var err))
        {
            message = err;
            return false;
        }

        _pins = GameLoopKeymapConverter.ExtractVisualPins(_baseXml);
        if (_pins.Count == 0)
        {
            message = "Active Beta keymap had 0 visualizable keys.";
            return false;
        }

        SnapshotOriginalCoords();
        _ = new WindowInteropHelper(_toolbarWindow).EnsureHandle();
        _toolbarStatusText.Text = $"{Truncate(_presetName, 18)} · {_pins.Count} keys (F8)";
        UpdateToolbarStyles();
        _trackTimer.Start();
        SyncToGameLoopViewport();

        if (!_canvasWindow.IsVisible)
        {
            message = $"Live Keymap Overlay armed ({_pins.Count} keys · press F8 anytime to show/hide) — focus PUBG in GameLoop!";
            return true;
        }

        message = $"Showing {_pins.Count} live keys over GameLoop! Press F8 anytime to toggle visibility.";
        return true;
    }

    public void ReloadFromDisk()
    {
        if (_disposed) return;
        if (GameLoopKeymapConverter.TryReadActiveBetaKeymapXml(out _presetName, out _baseXml, out _))
        {
            _pins = GameLoopKeymapConverter.ExtractVisualPins(_baseXml);
            SnapshotOriginalCoords();
            _toolbarStatusText.Text = $"{Truncate(_presetName, 18)} · {_pins.Count} keys (F8)";
            UpdateToolbarStyles();
            RebuildPinsVisual();
        }
    }

    private void SetFilter(KeymapPinCategory? category)
    {
        _categoryFilter = category;
        UpdateToolbarStyles();
        RebuildPinsVisual();
    }

    private void ToggleEditMode()
    {
        _editMode = !_editMode;
        ApplyCanvasWindowStyles();
        _editFrame.BorderThickness = _editMode ? new Thickness(2) : new Thickness(0);
        _editFrame.Background = _editMode
            ? new SolidColorBrush(Color.FromArgb(38, 10, 14, 22))
            : Brushes.Transparent;
        UpdateToolbarStyles();
        RebuildPinsVisual();
    }

    private void SnapshotOriginalCoords()
    {
        _originalCoords = _pins.ToDictionary(p => p.Id, p => (p.X, p.Y));
    }

    private void CycleOpacity()
    {
        _pinOpacity = _pinOpacity switch
        {
            > 0.85 => 0.68,
            > 0.58 => 0.45,
            _ => 0.92
        };
        _pinCanvas.Opacity = _pinOpacity;
        _opacityBtn.Content = $"{(int)Math.Round(_pinOpacity * 100)}%";
    }

    private void ResetModifiedPins()
    {
        foreach (var p in _pins)
        {
            if (_originalCoords.TryGetValue(p.Id, out var orig))
            {
                p.X = orig.X;
                p.Y = orig.Y;
            }
            p.IsModified = false;
        }
        _toolbarStatusText.Text = $"{Truncate(_presetName, 18)} · Reset (F8)";
        UpdateToolbarStyles();
        RebuildPinsVisual();
    }

    private void SaveEdits()
    {
        int changedCount = _pins.Count(p => p.IsModified);
        if (changedCount == 0)
        {
            StatusReported?.Invoke("Drag any key in Edit Mode first to move its position.", false);
            return;
        }

        var editedXml = GameLoopKeymapConverter.ApplyVisualPinEditsToXml(_baseXml, _pins);
        var result = GameLoopKeymapConverter.SaveOrQueueEditedKeymap(_presetName, editedXml, _pins.Count);
        if (result.Success)
        {
            _baseXml = editedXml;
            foreach (var p in _pins) p.IsModified = false;
            SnapshotOriginalCoords();
            if (_editMode) ToggleEditMode();
            else
            {
                UpdateToolbarStyles();
                RebuildPinsVisual();
            }
        }
        StatusReported?.Invoke(result.Message, result.Success);
    }

    private void UpdateToolbarStyles()
    {
        StyleChip(_filterAllBtn, _categoryFilter is null, Color.FromRgb(59, 130, 246));
        StyleChip(_filterCombatBtn, _categoryFilter == KeymapPinCategory.Combat, Color.FromRgb(56, 189, 248));
        StyleChip(_filterVehicleBtn, _categoryFilter == KeymapPinCategory.Vehicle, Color.FromRgb(245, 158, 11));
        StyleChip(_filterUtilityBtn, _categoryFilter == KeymapPinCategory.Utility, Color.FromRgb(167, 139, 250));
        StyleChip(_opacityBtn, _pinOpacity < 0.85, Color.FromRgb(148, 163, 184));
        StyleChip(_editModeBtn, _editMode, Color.FromRgb(79, 142, 247));

        int modified = _pins.Count(p => p.IsModified);
        _undoBtn.IsEnabled = modified > 0;
        _undoBtn.Visibility = modified > 0 ? Visibility.Visible : Visibility.Collapsed;
        StyleChip(_undoBtn, modified > 0, Color.FromRgb(245, 158, 11));

        _saveBtn.Content = modified > 0 ? $"Save ({modified})" : "Save";
        _saveBtn.IsEnabled = modified > 0;
        StyleChip(_saveBtn, modified > 0, Color.FromRgb(34, 197, 94));
    }

    private static Button CreateToolbarChip(string text, Action onClick)
    {
        var btn = new Button
        {
            Content = text,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Padding = new Thickness(9, 4, 9, 4),
            Margin = new Thickness(3, 0, 3, 0),
            Cursor = Cursors.Hand,
            Focusable = false,
            BorderThickness = new Thickness(1)
        };

        var template = new ControlTemplate(typeof(Button));
        var bd = new FrameworkElementFactory(typeof(Border));
        bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(11));
        bd.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        bd.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        bd.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding("BorderThickness") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        bd.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        cp.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        bd.AppendChild(cp);
        template.VisualTree = bd;
        btn.Template = template;

        btn.Click += (_, _) => onClick();
        return btn;
    }

    private static void StyleChip(Button btn, bool active, Color accent)
    {
        btn.Background = active
            ? new SolidColorBrush(Color.FromArgb(65, accent.R, accent.G, accent.B))
            : new SolidColorBrush(Color.FromArgb(24, 255, 255, 255));
        btn.BorderBrush = active
            ? new SolidColorBrush(Color.FromArgb(220, accent.R, accent.G, accent.B))
            : new SolidColorBrush(Color.FromArgb(40, 255, 255, 255));
        btn.Foreground = active
            ? Brushes.White
            : new SolidColorBrush(Color.FromRgb(186, 196, 212));
        btn.Opacity = btn.IsEnabled ? 1.0 : 0.42;
    }

    private void SyncToGameLoopViewport()
    {
        if (_disposed) return;

        if (_userPausedByHotkey)
        {
            HideBoth();
            return;
        }

        if (!TryFindGameLoopViewport(out var rect, out var topHwnd))
        {
            HideBoth();
            return;
        }

        // Only stay visible if GameLoop, Simple, or our own overlay/toolbar is in foreground (or GameLoop is not covered/minimized)
        var fg = GetForegroundWindow();
        var canvasHwnd = new WindowInteropHelper(_canvasWindow).Handle;
        var barHwnd = new WindowInteropHelper(_toolbarWindow).Handle;
        bool ownForeground = fg == topHwnd || fg == canvasHwnd || fg == barHwnd || IsOwnProcessWindow(fg);

        if (!ownForeground && !_editMode)
        {
            HideBoth();
            return;
        }

        double dpi = GetWindowDpiScale(topHwnd);
        double leftDip = rect.Left / dpi;
        double topDip = rect.Top / dpi;
        double widthDip = (rect.Right - rect.Left) / dpi;
        double heightDip = (rect.Bottom - rect.Top) / dpi;

        if (widthDip < 380 || heightDip < 240)
        {
            HideBoth();
            return;
        }

        bool sizeChanged = Math.Abs(widthDip - _viewportW) > 1.5 || Math.Abs(heightDip - _viewportH) > 1.5;
        bool posChanged = double.IsNaN(_lastLeft) || Math.Abs(leftDip - _lastLeft) > 1.0 || Math.Abs(topDip - _lastTop) > 1.0;

        if (sizeChanged || posChanged || !_canvasWindow.IsVisible)
        {
            _viewportW = widthDip;
            _viewportH = heightDip;
            _lastLeft = leftDip;
            _lastTop = topDip;

            _canvasWindow.Left = leftDip;
            _canvasWindow.Top = topDip;
            _canvasWindow.Width = widthDip;
            _canvasWindow.Height = heightDip;

            if (!_canvasWindow.IsVisible) _canvasWindow.Show();
            if (!_toolbarWindow.IsVisible) _toolbarWindow.Show();

            _toolbarWindow.UpdateLayout();
            double barW = _toolbarWindow.ActualWidth > 10 ? _toolbarWindow.ActualWidth : 520;
            _toolbarWindow.Left = leftDip + Math.Max(8, (widthDip - barW) / 2.0);
            _toolbarWindow.Top = topDip + 8;

            if (sizeChanged || _pinCanvas.Children.Count == 0)
                RebuildPinsVisual();
        }
    }

    private void RebuildPinsVisual()
    {
        _pinCanvas.Children.Clear();
        if (_viewportW < 100 || _viewportH < 100) return;

        foreach (var pin in _pins)
        {
            if (_categoryFilter is not null && pin.Category != _categoryFilter.Value)
                continue;

            var accent = pin.IsModified
                ? Color.FromRgb(34, 197, 94)
                : pin.Category switch
                {
                    KeymapPinCategory.Vehicle => Color.FromRgb(245, 158, 11),
                    KeymapPinCategory.Utility => Color.FromRgb(167, 139, 250),
                    _ => Color.FromRgb(56, 189, 248)
                };

            double cx = pin.X * _viewportW;
            double cy = pin.Y * _viewportH;

            // Optional joystick throw circle for WASD / Vehicle Joystick
            if (pin.RadiusNormalized > 0.01)
            {
                double rPx = pin.RadiusNormalized * _viewportH;
                var ring = new Ellipse
                {
                    Width = rPx * 2,
                    Height = rPx * 2,
                    Stroke = new SolidColorBrush(Color.FromArgb(160, accent.R, accent.G, accent.B)),
                    StrokeThickness = 1.6,
                    StrokeDashArray = [4, 3],
                    Fill = new SolidColorBrush(Color.FromArgb(24, accent.R, accent.G, accent.B)),
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(ring, cx - rPx);
                Canvas.SetTop(ring, cy - rPx);
                _pinCanvas.Children.Add(ring);
            }

            // Pin visual card centered on exact target dot
            var dot = new Ellipse
            {
                Width = 9,
                Height = 9,
                Fill = new SolidColorBrush(accent),
                Stroke = Brushes.White,
                StrokeThickness = 1.5,
                HorizontalAlignment = HorizontalAlignment.Center
            };

            var keyText = new TextBlock
            {
                Text = pin.KeyBadge,
                Foreground = Brushes.White,
                FontSize = 10.5,
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center
            };

            var keyPill = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(230, accent.R, accent.G, accent.B)),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(5, 1, 5, 1),
                Margin = new Thickness(0, 0, 5, 0),
                Child = keyText
            };

            var actionText = new TextBlock
            {
                Text = pin.IsHiddenInGameLoop ? $"{pin.ActionName} · HIDDEN" : pin.ActionName,
                Foreground = new SolidColorBrush(Color.FromRgb(236, 242, 250)),
                FontSize = 10.2,
                FontWeight = FontWeights.Medium,
                VerticalAlignment = VerticalAlignment.Center
            };

            var labelRow = new StackPanel { Orientation = Orientation.Horizontal };
            labelRow.Children.Add(keyPill);
            labelRow.Children.Add(actionText);

            var labelPill = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(215, 15, 18, 25)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(200, accent.R, accent.G, accent.B)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(5, 3, 7, 3),
                Margin = new Thickness(0, 3, 0, 0),
                Child = labelRow
            };

            var holder = new StackPanel
            {
                Orientation = Orientation.Vertical,
                HorizontalAlignment = HorizontalAlignment.Center,
                Cursor = _editMode ? Cursors.SizeAll : Cursors.Arrow,
                Tag = pin,
                ToolTip = $"{pin.KeyBadge} — {pin.ActionName}\nCategory: {pin.Category}{(pin.IsHiddenInGameLoop ? " (Hidden in GameLoop UI)" : "")}\nPosition: X={pin.X:F3}, Y={pin.Y:F3}"
            };
            holder.Children.Add(dot);
            holder.Children.Add(labelPill);

            if (_editMode)
            {
                holder.MouseLeftButtonDown += PinHolder_MouseLeftButtonDown;
                holder.MouseMove += PinHolder_MouseMove;
                holder.MouseLeftButtonUp += PinHolder_MouseLeftButtonUp;
            }

            holder.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double hw = holder.DesiredSize.Width;
            Canvas.SetLeft(holder, cx - (hw / 2.0));
            Canvas.SetTop(holder, cy - 4.5);
            _pinCanvas.Children.Add(holder);
        }
    }

    private void PinHolder_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_editMode || sender is not FrameworkElement { Tag: KeymapVisualPin pin } el) return;
        _draggingPin = pin;
        _draggingElement = el;
        _dragStartMouse = e.GetPosition(_pinCanvas);
        _dragOrigX = pin.X;
        _dragOrigY = pin.Y;
        el.CaptureMouse();
        e.Handled = true;
    }

    private void PinHolder_MouseMove(object sender, MouseEventArgs e)
    {
        if (_draggingPin is null || _draggingElement is null || _viewportW <= 1 || _viewportH <= 1) return;
        var pos = e.GetPosition(_pinCanvas);
        double dx = (pos.X - _dragStartMouse.X) / _viewportW;
        double dy = (pos.Y - _dragStartMouse.Y) / _viewportH;
        _draggingPin.X = Math.Clamp(_dragOrigX + dx, 0.01, 0.99);
        _draggingPin.Y = Math.Clamp(_dragOrigY + dy, 0.01, 0.99);
        _draggingPin.IsModified = true;

        double hw = _draggingElement.ActualWidth > 1 ? _draggingElement.ActualWidth : _draggingElement.DesiredSize.Width;
        Canvas.SetLeft(_draggingElement, (_draggingPin.X * _viewportW) - (hw / 2.0));
        Canvas.SetTop(_draggingElement, (_draggingPin.Y * _viewportH) - 4.5);
        _toolbarStatusText.Text = $"{_draggingPin.KeyBadge} ({_draggingPin.ActionName})  X={_draggingPin.X:F3}  Y={_draggingPin.Y:F3}";
    }

    private void PinHolder_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_draggingElement is null) return;
        _draggingElement.ReleaseMouseCapture();
        _draggingPin = null;
        _draggingElement = null;
        _toolbarStatusText.Text = $"{Truncate(_presetName, 20)} · Dragged (click Save)";
        UpdateToolbarStyles();
        RebuildPinsVisual();
        e.Handled = true;
    }

    private void ApplyCanvasWindowStyles()
    {
        var handle = new WindowInteropHelper(_canvasWindow).Handle;
        if (handle == IntPtr.Zero) return;
        long style = GetWindowLongPtr(handle, GwlExStyle).ToInt64();
        style |= WsExToolWindow | WsExNoActivate;
        if (_editMode)
            style &= ~WsExTransparent;
        else
            style |= WsExTransparent;
        SetWindowLongPtr(handle, GwlExStyle, new IntPtr(style));
    }

    private void ApplyToolbarWindowStyles()
    {
        var handle = new WindowInteropHelper(_toolbarWindow).Handle;
        if (handle == IntPtr.Zero) return;
        long style = GetWindowLongPtr(handle, GwlExStyle).ToInt64();
        SetWindowLongPtr(handle, GwlExStyle, new IntPtr(style | WsExToolWindow | WsExNoActivate));

        // Register global F8 hotkey so user can toggle Live Keys ON/OFF mid-game without Alt-Tabbing!
        if (!_hotkeyRegistered)
        {
            _hotkeyRegistered = RegisterHotKey(handle, HotKeyToggleId, 0, VkF8);
            if (_hotkeyRegistered && HwndSource.FromHwnd(handle) is { } src)
                src.AddHook(ToolbarWndProc);
        }
    }

    private IntPtr ToolbarWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotKey && wParam.ToInt32() == HotKeyToggleId)
        {
            _userPausedByHotkey = !_userPausedByHotkey;
            if (_userPausedByHotkey)
            {
                if (_editMode) ToggleEditMode();
                HideBoth();
            }
            else
            {
                SyncToGameLoopViewport();
            }
            handled = true;
        }
        return IntPtr.Zero;
    }

    private void HideBoth()
    {
        if (_canvasWindow.IsVisible) _canvasWindow.Hide();
        if (_toolbarWindow.IsVisible) _toolbarWindow.Hide();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _trackTimer.Stop();
        if (_hotkeyRegistered)
        {
            try
            {
                var handle = new WindowInteropHelper(_toolbarWindow).Handle;
                if (handle != IntPtr.Zero) UnregisterHotKey(handle, HotKeyToggleId);
            }
            catch { }
            _hotkeyRegistered = false;
        }
        try { _toolbarWindow.Close(); } catch { }
        try { _canvasWindow.Close(); } catch { }
        OverlayClosed?.Invoke();
    }

    private static bool TryFindGameLoopViewport(out RECT rect, out IntPtr topHwnd)
    {
        rect = default;
        topHwnd = IntPtr.Zero;

        IntPtr foundTop = IntPtr.Zero;
        long foundArea = 0;

        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) return true;
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0 || !IsGameLoopPid(pid)) return true;

            var title = GetWindowTitle(hwnd);
            if (title.Contains("Auxiliary", StringComparison.OrdinalIgnoreCase) ||
                title.Contains("Controller", StringComparison.OrdinalIgnoreCase))
                return true;

            if (GetWindowRect(hwnd, out var rc))
            {
                long w = rc.Right - rc.Left;
                long h = rc.Bottom - rc.Top;
                long area = w * h;
                if (w >= 480 && h >= 300 && area > foundArea)
                {
                    foundArea = area;
                    foundTop = hwnd;
                }
            }
            return true;
        }, IntPtr.Zero);

        if (foundTop == IntPtr.Zero) return false;
        topHwnd = foundTop;

        IntPtr bestChild = IntPtr.Zero;
        RECT bestChildRect = default;
        long bestChildArea = 0;
        EnumChildWindows(foundTop, (child, _) =>
        {
            if (!IsWindowVisible(child)) return true;
            if (GetWindowRect(child, out var crc))
            {
                long cw = crc.Right - crc.Left;
                long ch = crc.Bottom - crc.Top;
                long area = cw * ch;
                if (cw >= 400 && ch >= 260 && area > bestChildArea)
                {
                    bestChildArea = area;
                    bestChild = child;
                    bestChildRect = crc;
                }
            }
            return true;
        }, IntPtr.Zero);

        if (bestChild != IntPtr.Zero)
        {
            rect = bestChildRect;
            return true;
        }

        return GetWindowRect(foundTop, out rect);
    }

    private static bool IsGameLoopPid(uint pid)
    {
        try
        {
            using var p = Process.GetProcessById((int)pid);
            return GameLoopProcesses.Contains(p.ProcessName);
        }
        catch { return false; }
    }

    private static bool IsOwnProcessWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        GetWindowThreadProcessId(hwnd, out uint pid);
        return pid == (uint)Environment.ProcessId;
    }

    private static double GetWindowDpiScale(IntPtr hwnd)
    {
        try
        {
            uint dpi = GetDpiForWindow(hwnd);
            return dpi >= 72 ? dpi / 96.0 : 1.0;
        }
        catch { return 1.0; }
    }

    private static string GetWindowTitle(IntPtr hwnd)
    {
        var sb = new StringBuilder(256);
        _ = GetWindowTextW(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..(max - 1)] + "…";

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
