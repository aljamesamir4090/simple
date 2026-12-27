// Copyright (c) 2026 AL JAME SAMIR. All rights reserved.
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Simple;

/// <summary>
/// Right-side docked Keybinding Studio drawer + BlueStacks-style live keymap overlay anchored to GameLoop's
/// PUBG render viewport.
/// - View Mode: Crisp, clutter-free key letters right on top of each PUBG button (click-through, 0% interference).
/// - Edit Mode: BlueStacks-style round circular buttons with Drag-to-Move, Click-to-Rebind (press any key),
///   + Click Key / + Vehicle Key / + Utility Key adding, Delete, and Cancel / Save.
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
    private const double DrawerWidthDip = 278.0;

    private readonly Window _canvasWindow;
    private readonly Window _drawerWindow;
    private readonly Canvas _pinCanvas;
    private readonly Border _editFrame;

    // Right-side drawer UI controls
    private readonly TextBlock _drawerHeaderTitle;
    private readonly TextBlock _presetNameText;
    private readonly TextBlock _presetSubText;
    private readonly StackPanel _viewModeSection;
    private readonly StackPanel _editModeSection;
    private readonly StackPanel _keyListStack;
    private readonly CheckBox _displayKeysToggle;
    private readonly Slider _opacitySlider;
    private readonly TextBlock _opacityValueText;
    private readonly TextBlock _selectedPinHintText;
    private readonly Button _deleteSelectedBtn;
    private readonly Button _filterAllBtn;
    private readonly Button _filterCombatBtn;
    private readonly Button _filterVehicleBtn;
    private readonly Button _filterUtilityBtn;
    private readonly Border _bottomActionBar;
    private readonly Button _saveBtn;
    private readonly DispatcherTimer _trackTimer;

    private string _presetName = "";
    private string _baseXml = "";
    private List<KeymapVisualPin> _pins = [];
    private Dictionary<string, (double X, double Y, string Badge, int? Ascii)> _originalState = [];
    private KeymapPinCategory? _categoryFilter; // null = All
    private KeymapVisualPin? _selectedPin;
    private bool _editMode;
    private bool _displayKeysInGame = true;
    private double _pinOpacity = 0.88;
    private bool _disposed;
    private int _newKeyCounter;

    private double _viewportW = 1280;
    private double _viewportH = 720;
    private double _lastLeft = double.NaN;
    private double _lastTop = double.NaN;

    private KeymapVisualPin? _draggingPin;
    private FrameworkElement? _draggingElement;
    private Point _dragStartMouse;
    private double _dragOrigX;
    private double _dragOrigY;
    private bool _didDragMove;

    public event Action<string, bool>? StatusReported;
    public event Action? OverlayClosed;

    public bool IsOpen => !_disposed;

    public LiveKeymapOverlayController()
    {
        // 1. Transparent Canvas Window over PUBG viewport
        _pinCanvas = new Canvas
        {
            Background = Brushes.Transparent,
            ClipToBounds = false
        };

        _editFrame = new Border
        {
            BorderBrush = new SolidColorBrush(Color.FromArgb(165, 79, 142, 247)),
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
            Title = "Simple Live Keymap Canvas",
            Content = _editFrame
        };
        _canvasWindow.SourceInitialized += (_, _) => ApplyCanvasWindowStyles();
        _canvasWindow.PreviewKeyDown += HandleRebindKeyDown;

        // 2. Sleek Right-Side Docked Keybinding Studio Drawer (GameLoop / BlueStacks style)
        _drawerHeaderTitle = new TextBlock
        {
            Text = "Keybinding",
            Foreground = new SolidColorBrush(Color.FromRgb(242, 244, 247)),
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };

        var closeBtn = CreateGhostIconButton("×", Dispose);
        var headerDock = new DockPanel { Margin = new Thickness(16, 13, 12, 11) };
        DockPanel.SetDock(closeBtn, Dock.Right);
        headerDock.Children.Add(closeBtn);
        headerDock.Children.Add(_drawerHeaderTitle);

        // Preset info card
        _presetNameText = new TextBlock
        {
            Text = "Active Keymap",
            Foreground = new SolidColorBrush(Color.FromRgb(236, 240, 246)),
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        _presetSubText = new TextBlock
        {
            Text = "Alt+F8 to toggle",
            Foreground = new SolidColorBrush(Color.FromRgb(138, 148, 163)),
            FontSize = 11,
            Margin = new Thickness(0, 2, 0, 0)
        };
        var presetCardStack = new StackPanel();
        presetCardStack.Children.Add(_presetNameText);
        presetCardStack.Children.Add(_presetSubText);
        var presetCard = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(24, 27, 34)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(38, 43, 54)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 9, 12, 9),
            Margin = new Thickness(0, 0, 0, 10),
            Child = presetCardStack
        };

        // Filter chip row (shared between View & Edit)
        _filterAllBtn = CreateFilterChip("All", () => SetFilter(null));
        _filterCombatBtn = CreateFilterChip("Combat", () => SetFilter(KeymapPinCategory.Combat));
        _filterVehicleBtn = CreateFilterChip("Vehicle", () => SetFilter(KeymapPinCategory.Vehicle));
        _filterUtilityBtn = CreateFilterChip("Utility", () => SetFilter(KeymapPinCategory.Utility));

        var filterGrid = new UniformGrid { Columns = 4, Margin = new Thickness(0, 0, 0, 12) };
        filterGrid.Children.Add(_filterAllBtn);
        filterGrid.Children.Add(_filterCombatBtn);
        filterGrid.Children.Add(_filterVehicleBtn);
        filterGrid.Children.Add(_filterUtilityBtn);

        // --- VIEW MODE SECTION ---
        var editKeybindingBtn = CreatePrimaryButton("✎  Edit Keybinding", () => SetEditMode(true));
        editKeybindingBtn.Margin = new Thickness(0, 0, 0, 12);

        var mainModeLabel = new TextBlock
        {
            Text = "Main Mode Keys",
            Foreground = new SolidColorBrush(Color.FromRgb(198, 206, 218)),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(2, 0, 0, 7)
        };

        _keyListStack = new StackPanel();
        var keyListScroll = new ScrollViewer
        {
            MaxHeight = 250,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _keyListStack,
            Margin = new Thickness(0, 0, 0, 12)
        };
        var keyListCard = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(20, 22, 28)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(34, 39, 49)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8, 6, 8, 6),
            Margin = new Thickness(0, 0, 0, 12),
            Child = keyListScroll
        };

        _viewModeSection = new StackPanel();
        _viewModeSection.Children.Add(editKeybindingBtn);
        _viewModeSection.Children.Add(mainModeLabel);
        _viewModeSection.Children.Add(keyListCard);

        // --- EDIT MODE SECTION (Add Controls + Selected Rebind/Delete) ---
        var addHeader = new TextBlock
        {
            Text = "Add Key to Game (click to place)",
            Foreground = new SolidColorBrush(Color.FromRgb(176, 185, 198)),
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(2, 0, 0, 8)
        };

        var addTilesGrid = new UniformGrid { Columns = 3, Margin = new Thickness(0, 0, 0, 12) };
        addTilesGrid.Children.Add(CreateAddControlTile("A", "Click Key", Color.FromRgb(56, 189, 248), () => AddNewPin(KeymapPinCategory.Combat, KeymapPinTargetKind.ControlSelf)));
        addTilesGrid.Children.Add(CreateAddControlTile("W", "Vehicle", Color.FromRgb(245, 158, 11), () => AddNewPin(KeymapPinCategory.Vehicle, KeymapPinTargetKind.DriveKey)));
        addTilesGrid.Children.Add(CreateAddControlTile("+", "Utility", Color.FromRgb(167, 139, 250), () => AddNewPin(KeymapPinCategory.Utility, KeymapPinTargetKind.ControlSelf)));

        _selectedPinHintText = new TextBlock
        {
            Text = "Click any round button on screen to select, drag to move, or press a key to rebind.",
            Foreground = new SolidColorBrush(Color.FromRgb(152, 162, 178)),
            FontSize = 11.2,
            TextWrapping = TextWrapping.Wrap
        };
        _deleteSelectedBtn = CreateDangerButton("Delete Selected Key", DeleteSelectedPin);
        _deleteSelectedBtn.Margin = new Thickness(0, 8, 0, 0);
        _deleteSelectedBtn.Visibility = Visibility.Collapsed;

        var selectedStack = new StackPanel();
        selectedStack.Children.Add(_selectedPinHintText);
        selectedStack.Children.Add(_deleteSelectedBtn);
        var selectedCard = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(22, 26, 34)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(42, 50, 66)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(11, 9, 11, 9),
            Margin = new Thickness(0, 0, 0, 12),
            Child = selectedStack
        };

        _editModeSection = new StackPanel { Visibility = Visibility.Collapsed };
        _editModeSection.Children.Add(addHeader);
        _editModeSection.Children.Add(addTilesGrid);
        _editModeSection.Children.Add(selectedCard);

        // --- ASSIST SETTINGS (Shared: Display Toggle + Key Transparency Slider) ---
        var assistLabel = new TextBlock
        {
            Text = "Assist Settings",
            Foreground = new SolidColorBrush(Color.FromRgb(198, 206, 218)),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(2, 2, 0, 8)
        };

        _displayKeysToggle = new CheckBox
        {
            IsChecked = true,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = Cursors.Hand,
            Focusable = false
        };
        _displayKeysToggle.Checked += (_, _) => SetDisplayKeysVisible(true);
        _displayKeysToggle.Unchecked += (_, _) => SetDisplayKeysVisible(false);

        var displayRow = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        DockPanel.SetDock(_displayKeysToggle, Dock.Right);
        displayRow.Children.Add(_displayKeysToggle);
        displayRow.Children.Add(new TextBlock
        {
            Text = "Display keybindings in game",
            Foreground = new SolidColorBrush(Color.FromRgb(210, 218, 228)),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        });

        _opacityValueText = new TextBlock
        {
            Text = "88%",
            Foreground = new SolidColorBrush(Color.FromRgb(166, 176, 190)),
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center
        };
        var opacityLabelRow = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        DockPanel.SetDock(_opacityValueText, Dock.Right);
        opacityLabelRow.Children.Add(_opacityValueText);
        opacityLabelRow.Children.Add(new TextBlock
        {
            Text = "Key transparency",
            Foreground = new SolidColorBrush(Color.FromRgb(166, 176, 190)),
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center
        });

        _opacitySlider = new Slider
        {
            Minimum = 15,
            Maximum = 100,
            Value = 88,
            IsSnapToTickEnabled = true,
            TickFrequency = 1,
            Cursor = Cursors.Hand,
            Focusable = false
        };
        _opacitySlider.ValueChanged += (_, e) =>
        {
            _pinOpacity = e.NewValue / 100.0;
            _pinCanvas.Opacity = _pinOpacity;
            _opacityValueText.Text = $"{(int)Math.Round(e.NewValue)}%";
        };

        var assistStack = new StackPanel();
        assistStack.Children.Add(displayRow);
        assistStack.Children.Add(opacityLabelRow);
        assistStack.Children.Add(_opacitySlider);
        var assistCard = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(20, 22, 28)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(34, 39, 49)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 10, 12, 10),
            Child = assistStack
        };

        // Main scrollable body of the drawer
        var bodyStack = new StackPanel { Margin = new Thickness(14, 4, 14, 14) };
        bodyStack.Children.Add(presetCard);
        bodyStack.Children.Add(filterGrid);
        bodyStack.Children.Add(_viewModeSection);
        bodyStack.Children.Add(_editModeSection);
        bodyStack.Children.Add(assistLabel);
        bodyStack.Children.Add(assistCard);

        var bodyScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = bodyStack
        };

        // Sticky Bottom Cancel / Save Bar (shown in Edit Mode)
        var cancelBtn = CreateSecondaryButton("Cancel", CancelEditMode);
        _saveBtn = CreatePrimaryButton("Save", SaveEdits);

        var bottomGrid = new Grid { Margin = new Thickness(14, 10, 14, 12) };
        bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(cancelBtn, 0);
        Grid.SetColumn(_saveBtn, 2);
        bottomGrid.Children.Add(cancelBtn);
        bottomGrid.Children.Add(_saveBtn);

        _bottomActionBar = new Border
        {
            BorderBrush = new SolidColorBrush(Color.FromRgb(36, 41, 52)),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Background = new SolidColorBrush(Color.FromRgb(18, 20, 26)),
            Visibility = Visibility.Collapsed,
            Child = bottomGrid
        };

        var rootGrid = new Grid();
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(headerDock, 0);
        Grid.SetRow(bodyScroll, 1);
        Grid.SetRow(_bottomActionBar, 2);
        rootGrid.Children.Add(headerDock);
        rootGrid.Children.Add(bodyScroll);
        rootGrid.Children.Add(_bottomActionBar);

        var drawerChrome = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(246, 17, 19, 25)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(42, 48, 60)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Child = rootGrid,
            Effect = new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 22,
                ShadowDepth = 4,
                Opacity = 0.60
            }
        };

        _drawerWindow = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            Topmost = true,
            ShowInTaskbar = false,
            ShowActivated = false,
            Width = DrawerWidthDip,
            Height = 640,
            ResizeMode = ResizeMode.NoResize,
            Title = "Simple Keybinding Studio",
            Content = drawerChrome
        };
        _drawerWindow.SourceInitialized += (_, _) => ApplyDrawerWindowStyles();
        _drawerWindow.PreviewKeyDown += HandleRebindKeyDown;

        _trackTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(80)
        };
        _trackTimer.Tick += (_, _) => SyncToGameLoopViewport();

        UpdateFilterAndActionStyles();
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

        SnapshotOriginalState();
        UpdatePresetHeader();
        RebuildKeyListPanel();
        UpdateFilterAndActionStyles();
        _trackTimer.Start();
        SyncToGameLoopViewport();

        if (!_canvasWindow.IsVisible)
        {
            message = $"Keybinding Studio armed ({_pins.Count} keys · Alt+F8 to toggle) — focus PUBG in GameLoop!";
            return true;
        }

        message = $"Keybinding Studio open ({_pins.Count} keys · Alt+F8 to toggle).";
        return true;
    }

    public void ReloadFromDisk()
    {
        if (_disposed) return;
        if (GameLoopKeymapConverter.TryReadActiveBetaKeymapXml(out _presetName, out _baseXml, out _))
        {
            _pins = GameLoopKeymapConverter.ExtractVisualPins(_baseXml);
            _selectedPin = null;
            SnapshotOriginalState();
            UpdatePresetHeader();
            RebuildKeyListPanel();
            UpdateFilterAndActionStyles();
            RebuildPinsVisual();
        }
    }

    private void UpdatePresetHeader()
    {
        int activeCount = _pins.Count(p => !p.IsDeleted);
        _presetNameText.Text = Truncate(_presetName, 26);
        _presetSubText.Text = $"{activeCount} keys · Alt+F8 to toggle";
    }

    private void SetDisplayKeysVisible(bool visible)
    {
        _displayKeysInGame = visible;
        _pinCanvas.Visibility = (_displayKeysInGame || _editMode) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetFilter(KeymapPinCategory? category)
    {
        _categoryFilter = category;
        UpdateFilterAndActionStyles();
        RebuildKeyListPanel();
        RebuildPinsVisual();
    }

    private void SetEditMode(bool enable)
    {
        _editMode = enable;
        _selectedPin = null;
        ApplyCanvasWindowStyles();
        ApplyDrawerWindowStyles();

        _drawerHeaderTitle.Text = _editMode ? "Edit Current Keybinding" : "Keybinding";
        _viewModeSection.Visibility = _editMode ? Visibility.Collapsed : Visibility.Visible;
        _editModeSection.Visibility = _editMode ? Visibility.Visible : Visibility.Collapsed;
        _bottomActionBar.Visibility = _editMode ? Visibility.Visible : Visibility.Collapsed;
        _pinCanvas.Visibility = (_displayKeysInGame || _editMode) ? Visibility.Visible : Visibility.Collapsed;

        _editFrame.BorderThickness = _editMode ? new Thickness(2) : new Thickness(0);
        _editFrame.Background = _editMode
            ? new SolidColorBrush(Color.FromArgb(46, 10, 14, 22))
            : Brushes.Transparent;

        UpdateSelectedPinInspector();
        UpdateFilterAndActionStyles();
        RebuildPinsVisual();
    }

    private void SnapshotOriginalState()
    {
        _originalState = _pins
            .Where(p => !p.IsNew)
            .ToDictionary(p => p.Id, p => (p.X, p.Y, p.KeyBadge, p.ReboundAsciiCode));
    }

    private void CancelEditMode()
    {
        _pins.RemoveAll(p => p.IsNew);
        foreach (var p in _pins)
        {
            if (_originalState.TryGetValue(p.Id, out var orig))
            {
                p.X = orig.X;
                p.Y = orig.Y;
                p.KeyBadge = orig.Badge;
                p.ReboundAsciiCode = orig.Ascii;
            }
            p.IsModified = false;
            p.IsDeleted = false;
        }
        _selectedPin = null;
        UpdatePresetHeader();
        RebuildKeyListPanel();
        SetEditMode(false);
    }

    private void AddNewPin(KeymapPinCategory category, KeymapPinTargetKind targetKind)
    {
        if (!_editMode) SetEditMode(true);
        _newKeyCounter++;
        // Offset each newly added pin slightly so multiple adds don't stack directly on top of each other
        double jitterX = ((_newKeyCounter % 5) - 2) * 0.035;
        double jitterY = (((_newKeyCounter / 5) % 3) - 1) * 0.045;

        var defaultKey = category == KeymapPinCategory.Vehicle ? "K" : "X";
        int defaultAscii = category == KeymapPinCategory.Vehicle ? 75 : 88;

        var newPin = new KeymapVisualPin
        {
            Id = $"new_{_newKeyCounter}_{Environment.TickCount64}",
            KeyBadge = defaultKey,
            ActionName = category == KeymapPinCategory.Vehicle ? "Custom Vehicle Key" : "Custom Tap Key",
            Category = category,
            IsHiddenInGameLoop = targetKind == KeymapPinTargetKind.DriveKey,
            TargetKind = targetKind,
            ControlIndex = -1,
            SubIndices = [],
            X = Math.Clamp(0.50 + jitterX, 0.15, 0.85),
            Y = Math.Clamp(0.50 + jitterY, 0.15, 0.85),
            RadiusNormalized = 0,
            IsModified = true,
            IsNew = true,
            ReboundAsciiCode = defaultAscii
        };

        _pins.Add(newPin);
        if (_categoryFilter is not null && _categoryFilter != category)
            _categoryFilter = null; // show all so newly added pin is immediately visible!

        _selectedPin = newPin;
        UpdatePresetHeader();
        UpdateSelectedPinInspector();
        UpdateFilterAndActionStyles();
        RebuildPinsVisual();
        _canvasWindow.Activate();
    }

    private void DeleteSelectedPin()
    {
        if (_selectedPin is null) return;
        if (_selectedPin.IsNew)
            _pins.Remove(_selectedPin);
        else
            _selectedPin.IsDeleted = true;

        _selectedPin = null;
        UpdatePresetHeader();
        UpdateSelectedPinInspector();
        UpdateFilterAndActionStyles();
        RebuildPinsVisual();
    }

    private void HandleRebindKeyDown(object sender, KeyEventArgs e)
    {
        if (!_editMode || _selectedPin is null) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape)
        {
            _selectedPin = null;
            UpdateSelectedPinInspector();
            RebuildPinsVisual();
            e.Handled = true;
            return;
        }
        if (key == Key.Delete)
        {
            DeleteSelectedPin();
            e.Handled = true;
            return;
        }

        if (TryMapWpfKeyToGameLoopAscii(key, out int ascii, out string badge))
        {
            _selectedPin.ReboundAsciiCode = ascii;
            _selectedPin.KeyBadge = badge;
            _selectedPin.IsModified = true;
            UpdateSelectedPinInspector();
            UpdateFilterAndActionStyles();
            RebuildPinsVisual();
            e.Handled = true;
        }
    }

    private void UpdateSelectedPinInspector()
    {
        if (_selectedPin is null)
        {
            _selectedPinHintText.Text = "Click any round button on screen to select, drag to move, or press any keyboard key to rebind.";
            _deleteSelectedBtn.Visibility = Visibility.Collapsed;
            return;
        }

        bool canRebind = _selectedPin.TargetKind is KeymapPinTargetKind.ControlSelf or KeymapPinTargetKind.DriveKey;
        _selectedPinHintText.Text = canRebind
            ? $"Selected: [{_selectedPin.KeyBadge}] {_selectedPin.ActionName}\nPress ANY key to rebind · Drag to move · X={_selectedPin.X:F3}, Y={_selectedPin.Y:F3}"
            : $"Selected: [{_selectedPin.KeyBadge}] {_selectedPin.ActionName}\nDrag to move · X={_selectedPin.X:F3}, Y={_selectedPin.Y:F3}";
        _deleteSelectedBtn.Visibility = Visibility.Visible;
    }

    private void SaveEdits()
    {
        int changedCount = _pins.Count(p => p.IsModified || p.IsNew || p.IsDeleted || p.ReboundAsciiCode.HasValue);
        if (changedCount == 0)
        {
            SetEditMode(false);
            return;
        }

        var editedXml = GameLoopKeymapConverter.ApplyVisualPinEditsToXml(_baseXml, _pins);
        int activeCount = _pins.Count(p => !p.IsDeleted);
        var result = GameLoopKeymapConverter.SaveOrQueueEditedKeymap(_presetName, editedXml, activeCount);
        if (result.Success)
        {
            _baseXml = editedXml;
            _pins = GameLoopKeymapConverter.ExtractVisualPins(_baseXml);
            _selectedPin = null;
            SnapshotOriginalState();
            UpdatePresetHeader();
            RebuildKeyListPanel();
            SetEditMode(false);
        }
        StatusReported?.Invoke(result.Message, result.Success);
    }

    private void RebuildKeyListPanel()
    {
        _keyListStack.Children.Clear();
        foreach (var pin in _pins.Where(p => !p.IsDeleted))
        {
            if (_categoryFilter is not null && pin.Category != _categoryFilter.Value)
                continue;

            var accent = pin.Category switch
            {
                KeymapPinCategory.Vehicle => Color.FromRgb(245, 158, 11),
                KeymapPinCategory.Utility => Color.FromRgb(167, 139, 250),
                _ => Color.FromRgb(124, 176, 255)
            };

            var row = new DockPanel { Margin = new Thickness(4, 3, 4, 3) };
            var actionLbl = new TextBlock
            {
                Text = pin.IsHiddenInGameLoop ? $"{pin.ActionName} · Hidden" : pin.ActionName,
                Foreground = new SolidColorBrush(Color.FromRgb(152, 162, 176)),
                FontSize = 11.2,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            DockPanel.SetDock(actionLbl, Dock.Right);
            row.Children.Add(actionLbl);
            row.Children.Add(new TextBlock
            {
                Text = $"[{pin.KeyBadge}]",
                Foreground = new SolidColorBrush(accent),
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            });

            _keyListStack.Children.Add(row);
        }
    }

    private void UpdateFilterAndActionStyles()
    {
        StyleChip(_filterAllBtn, _categoryFilter is null, Color.FromRgb(79, 142, 247));
        StyleChip(_filterCombatBtn, _categoryFilter == KeymapPinCategory.Combat, Color.FromRgb(56, 189, 248));
        StyleChip(_filterVehicleBtn, _categoryFilter == KeymapPinCategory.Vehicle, Color.FromRgb(245, 158, 11));
        StyleChip(_filterUtilityBtn, _categoryFilter == KeymapPinCategory.Utility, Color.FromRgb(167, 139, 250));

        int modified = _pins.Count(p => p.IsModified || p.IsNew || p.IsDeleted || p.ReboundAsciiCode.HasValue);
        _saveBtn.Content = modified > 0 ? $"Save ({modified})" : "Save";
    }

    private void SyncToGameLoopViewport()
    {
        if (_disposed) return;

        if (!TryFindGameLoopViewport(out var rect, out var topHwnd))
        {
            HideBoth();
            return;
        }

        var fg = GetForegroundWindow();
        var canvasHwnd = new WindowInteropHelper(_canvasWindow).Handle;
        var drawerHwnd = new WindowInteropHelper(_drawerWindow).Handle;
        bool ownForeground = fg == topHwnd || fg == canvasHwnd || fg == drawerHwnd || IsOwnProcessWindow(fg);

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

            // Dock the Keybinding Studio Drawer cleanly on the RIGHT edge (outside if space permits, or inside right edge when fullscreen!)
            double workRight = SystemParameters.WorkArea.Right;
            double desiredDrawerLeft = leftDip + widthDip + 6;
            if (desiredDrawerLeft + DrawerWidthDip > workRight)
                desiredDrawerLeft = leftDip + widthDip - DrawerWidthDip - 8;

            _drawerWindow.Left = desiredDrawerLeft;
            _drawerWindow.Top = topDip;
            _drawerWindow.Height = Math.Max(420, heightDip);

            if (!_canvasWindow.IsVisible) _canvasWindow.Show();
            if (!_drawerWindow.IsVisible) _drawerWindow.Show();

            if (sizeChanged || _pinCanvas.Children.Count == 0)
                RebuildPinsVisual();
        }
    }

    private void RebuildPinsVisual()
    {
        _pinCanvas.Children.Clear();
        if (_viewportW < 100 || _viewportH < 100) return;

        foreach (var pin in _pins.Where(p => !p.IsDeleted))
        {
            if (_categoryFilter is not null && pin.Category != _categoryFilter.Value)
                continue;

            bool isSelected = ReferenceEquals(pin, _selectedPin);
            var accent = isSelected
                ? Color.FromRgb(255, 255, 255)
                : (pin.IsModified || pin.IsNew)
                    ? Color.FromRgb(34, 197, 94)
                    : pin.Category switch
                    {
                        KeymapPinCategory.Vehicle => Color.FromRgb(245, 158, 11),
                        KeymapPinCategory.Utility => Color.FromRgb(167, 139, 250),
                        _ => Color.FromRgb(56, 189, 248)
                    };

            double cx = pin.X * _viewportW;
            double cy = pin.Y * _viewportH;

            // Joystick throw circle shown cleanly in Edit Mode
            if (_editMode && pin.RadiusNormalized > 0.01)
            {
                double rPx = pin.RadiusNormalized * _viewportH;
                var ring = new Ellipse
                {
                    Width = rPx * 2,
                    Height = rPx * 2,
                    Stroke = new SolidColorBrush(Color.FromArgb(170, accent.R, accent.G, accent.B)),
                    StrokeThickness = 1.6,
                    StrokeDashArray = [4, 3],
                    Fill = new SolidColorBrush(Color.FromArgb(24, accent.R, accent.G, accent.B)),
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(ring, cx - rPx);
                Canvas.SetTop(ring, cy - rPx);
                _pinCanvas.Children.Add(ring);
            }

            FrameworkElement holder;
            if (_editMode)
            {
                // BlueStacks-style round keycap button in Edit Mode
                bool isShortKey = pin.KeyBadge.Length <= 2;
                var keyText = new TextBlock
                {
                    Text = pin.KeyBadge,
                    Foreground = Brushes.White,
                    FontSize = isShortKey ? 12.5 : 10.5,
                    FontWeight = FontWeights.Bold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };

                var circleBtn = new Border
                {
                    MinWidth = 34,
                    Height = 34,
                    Padding = isShortKey ? new Thickness(0) : new Thickness(9, 0, 9, 0),
                    CornerRadius = new CornerRadius(17),
                    Background = isSelected
                        ? new SolidColorBrush(Color.FromArgb(238, 45, 92, 184))
                        : new SolidColorBrush(Color.FromArgb(218, 16, 20, 28)),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(245, accent.R, accent.G, accent.B)),
                    BorderThickness = new Thickness(isSelected ? 2.5 : 2),
                    Child = keyText,
                    Cursor = Cursors.SizeAll,
                    Tag = pin,
                    ToolTip = $"{pin.KeyBadge} — {pin.ActionName}\nClick to select & press any key to rebind · Drag to move",
                    Effect = new DropShadowEffect
                    {
                        Color = Colors.Black,
                        BlurRadius = 10,
                        ShadowDepth = 2,
                        Opacity = 0.65
                    }
                };
                circleBtn.MouseLeftButtonDown += PinHolder_MouseLeftButtonDown;
                circleBtn.MouseMove += PinHolder_MouseMove;
                circleBtn.MouseLeftButtonUp += PinHolder_MouseLeftButtonUp;
                holder = circleBtn;
            }
            else
            {
                // View Mode: ONLY clean crisp key letter right on top of the button
                var letterText = new TextBlock
                {
                    Text = pin.KeyBadge,
                    Foreground = new SolidColorBrush(Color.FromRgb(248, 250, 252)),
                    FontSize = pin.KeyBadge.Length <= 2 ? 13 : 10.5,
                    FontWeight = FontWeights.Bold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    IsHitTestVisible = false,
                    Tag = pin,
                    Effect = new DropShadowEffect
                    {
                        Color = Colors.Black,
                        BlurRadius = 5,
                        ShadowDepth = 1,
                        Opacity = 0.95
                    }
                };
                holder = letterText;
            }

            holder.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double hw = holder.DesiredSize.Width;
            double hh = holder.DesiredSize.Height;
            Canvas.SetLeft(holder, cx - (hw / 2.0));
            Canvas.SetTop(holder, cy - (hh / 2.0));
            _pinCanvas.Children.Add(holder);
        }
    }

    private void PinHolder_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_editMode || sender is not FrameworkElement { Tag: KeymapVisualPin pin } el) return;
        _selectedPin = pin;
        _draggingPin = pin;
        _draggingElement = el;
        _dragStartMouse = e.GetPosition(_pinCanvas);
        _dragOrigX = pin.X;
        _dragOrigY = pin.Y;
        _didDragMove = false;
        el.CaptureMouse();
        UpdateSelectedPinInspector();
        _canvasWindow.Activate();
        e.Handled = true;
    }

    private void PinHolder_MouseMove(object sender, MouseEventArgs e)
    {
        if (_draggingPin is null || _draggingElement is null || _viewportW <= 1 || _viewportH <= 1) return;
        var pos = e.GetPosition(_pinCanvas);
        double dxPx = pos.X - _dragStartMouse.X;
        double dyPx = pos.Y - _dragStartMouse.Y;
        if (Math.Abs(dxPx) > 2 || Math.Abs(dyPx) > 2) _didDragMove = true;
        if (!_didDragMove) return;

        _draggingPin.X = Math.Clamp(_dragOrigX + (dxPx / _viewportW), 0.01, 0.99);
        _draggingPin.Y = Math.Clamp(_dragOrigY + (dyPx / _viewportH), 0.01, 0.99);
        _draggingPin.IsModified = true;

        double hw = _draggingElement.ActualWidth > 1 ? _draggingElement.ActualWidth : _draggingElement.DesiredSize.Width;
        double hh = _draggingElement.ActualHeight > 1 ? _draggingElement.ActualHeight : _draggingElement.DesiredSize.Height;
        Canvas.SetLeft(_draggingElement, (_draggingPin.X * _viewportW) - (hw / 2.0));
        Canvas.SetTop(_draggingElement, (_draggingPin.Y * _viewportH) - (hh / 2.0));
        UpdateSelectedPinInspector();
    }

    private void PinHolder_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_draggingElement is null) return;
        _draggingElement.ReleaseMouseCapture();
        _draggingPin = null;
        _draggingElement = null;
        UpdateFilterAndActionStyles();
        RebuildPinsVisual();
        e.Handled = true;
    }

    private void ApplyCanvasWindowStyles()
    {
        var handle = new WindowInteropHelper(_canvasWindow).Handle;
        if (handle == IntPtr.Zero) return;
        long style = GetWindowLongPtr(handle, GwlExStyle).ToInt64();
        style |= WsExToolWindow;
        if (_editMode)
        {
            style &= ~WsExTransparent;
            style &= ~WsExNoActivate; // allow keyboard focus in Edit Mode for instant click-to-rebind!
        }
        else
        {
            style |= WsExTransparent | WsExNoActivate;
        }
        SetWindowLongPtr(handle, GwlExStyle, new IntPtr(style));
    }

    private void ApplyDrawerWindowStyles()
    {
        var handle = new WindowInteropHelper(_drawerWindow).Handle;
        if (handle == IntPtr.Zero) return;
        long style = GetWindowLongPtr(handle, GwlExStyle).ToInt64();
        style |= WsExToolWindow;
        if (_editMode) style &= ~WsExNoActivate;
        else style |= WsExNoActivate;
        SetWindowLongPtr(handle, GwlExStyle, new IntPtr(style));
    }

    private void HideBoth()
    {
        if (_canvasWindow.IsVisible) _canvasWindow.Hide();
        if (_drawerWindow.IsVisible) _drawerWindow.Hide();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _trackTimer.Stop();
        try { _drawerWindow.Close(); } catch { }
        try { _canvasWindow.Close(); } catch { }
        OverlayClosed?.Invoke();
    }

    // ---------- Clean Programmatic Styled UI Factories ----------

    private static Button CreateFilterChip(string text, Action onClick)
    {
        var btn = CreateRoundedButton(text, onClick, 10.5, new Thickness(4, 5, 4, 5), 8);
        btn.Margin = new Thickness(2, 0, 2, 0);
        return btn;
    }

    private static Button CreatePrimaryButton(string text, Action onClick)
    {
        var btn = CreateRoundedButton(text, onClick, 12, new Thickness(12, 8, 12, 8), 9);
        btn.Background = new SolidColorBrush(Color.FromRgb(79, 142, 247));
        btn.BorderBrush = new SolidColorBrush(Color.FromRgb(99, 157, 249));
        btn.Foreground = Brushes.White;
        return btn;
    }

    private static Button CreateSecondaryButton(string text, Action onClick)
    {
        var btn = CreateRoundedButton(text, onClick, 12, new Thickness(12, 8, 12, 8), 9);
        btn.Background = new SolidColorBrush(Color.FromRgb(28, 32, 41));
        btn.BorderBrush = new SolidColorBrush(Color.FromRgb(48, 54, 68));
        btn.Foreground = new SolidColorBrush(Color.FromRgb(220, 226, 236));
        return btn;
    }

    private static Button CreateDangerButton(string text, Action onClick)
    {
        var btn = CreateRoundedButton(text, onClick, 11.2, new Thickness(10, 6, 10, 6), 8);
        btn.Background = new SolidColorBrush(Color.FromArgb(45, 239, 68, 68));
        btn.BorderBrush = new SolidColorBrush(Color.FromArgb(165, 239, 68, 68));
        btn.Foreground = new SolidColorBrush(Color.FromRgb(252, 165, 165));
        return btn;
    }

    private static Button CreateGhostIconButton(string text, Action onClick)
    {
        var btn = CreateRoundedButton(text, onClick, 14, new Thickness(8, 2, 8, 2), 7);
        btn.Background = Brushes.Transparent;
        btn.BorderBrush = Brushes.Transparent;
        btn.Foreground = new SolidColorBrush(Color.FromRgb(180, 190, 204));
        return btn;
    }

    private static Button CreateAddControlTile(string glyph, string label, Color accent, Action onClick)
    {
        var iconCircle = new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(14),
            Background = new SolidColorBrush(Color.FromArgb(40, accent.R, accent.G, accent.B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(190, accent.R, accent.G, accent.B)),
            BorderThickness = new Thickness(1.5),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = new TextBlock
            {
                Text = glyph,
                Foreground = Brushes.White,
                FontSize = 11.5,
                FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };

        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        stack.Children.Add(iconCircle);
        stack.Children.Add(new TextBlock
        {
            Text = label,
            Foreground = new SolidColorBrush(Color.FromRgb(204, 212, 224)),
            FontSize = 10.2,
            FontWeight = FontWeights.Medium,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 5, 0, 0)
        });

        var btn = CreateRoundedButton("", onClick, 11, new Thickness(4, 9, 4, 8), 10);
        btn.Content = stack;
        btn.Margin = new Thickness(3, 0, 3, 0);
        btn.Background = new SolidColorBrush(Color.FromRgb(24, 27, 35));
        btn.BorderBrush = new SolidColorBrush(Color.FromRgb(42, 48, 60));
        return btn;
    }

    private static Button CreateRoundedButton(string text, Action onClick, double fontSize, Thickness padding, double radius)
    {
        var btn = new Button
        {
            Content = text,
            FontSize = fontSize,
            FontWeight = FontWeights.SemiBold,
            Padding = padding,
            Cursor = Cursors.Hand,
            Focusable = false,
            BorderThickness = new Thickness(1)
        };

        var template = new ControlTemplate(typeof(Button));
        var bd = new FrameworkElementFactory(typeof(Border));
        bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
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
            : new SolidColorBrush(Color.FromArgb(20, 255, 255, 255));
        btn.BorderBrush = active
            ? new SolidColorBrush(Color.FromArgb(220, accent.R, accent.G, accent.B))
            : new SolidColorBrush(Color.FromArgb(38, 255, 255, 255));
        btn.Foreground = active
            ? Brushes.White
            : new SolidColorBrush(Color.FromRgb(176, 186, 200));
    }

    private static bool TryMapWpfKeyToGameLoopAscii(Key key, out int ascii, out string badge)
    {
        ascii = 0;
        badge = "";
        if (key is >= Key.A and <= Key.Z)
        {
            ascii = 65 + (key - Key.A);
            badge = key.ToString();
            return true;
        }
        if (key is >= Key.D0 and <= Key.D9)
        {
            ascii = 48 + (key - Key.D0);
            badge = (key - Key.D0).ToString(CultureInfo.InvariantCulture);
            return true;
        }
        switch (key)
        {
            case Key.Space: ascii = 32; badge = "Space"; return true;
            case Key.Tab: ascii = 9; badge = "Tab"; return true;
            case Key.LeftShift or Key.RightShift: ascii = 16; badge = "Shift"; return true;
            case Key.LeftCtrl or Key.RightCtrl: ascii = 17; badge = "Ctrl"; return true;
            case Key.LeftAlt or Key.RightAlt: ascii = 18; badge = "Alt"; return true;
            case Key.Oem3: ascii = 192; badge = "~"; return true;
            case Key.CapsLock: ascii = 20; badge = "Caps"; return true;
            default: return false;
        }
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
}
