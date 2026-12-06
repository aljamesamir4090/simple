using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.IO;
using System.Linq;
using System.Diagnostics;
using Microsoft.Win32;

namespace Simple;

public partial class MainWindow : Window
{
    private readonly string _settingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Simple", "settings.json");
    private SettingsSnapshot _savedSettings = new();
    private bool _loadingSettings = true;
    private string _selectedSettingsSection = "Game";
    private static readonly (string Group, string Name, string Glyph)[] SettingsSections =
    {
        ("EMULATOR", "Game", "\uE7FC"),
        ("EMULATOR", "Window", "\uE7F4"),
        ("EMULATOR", "Device", "\uE8EA"),
        ("EMULATOR", "Mouse & Keys", "\uE765"),
        ("EMULATOR", "Pro Keymap", "\uE765"),
        ("EMULATOR", "Performance", "\uE9D9"),
        ("EMULATOR", "Game Boost", "\uE945"),
        ("APP", "General", "\uE713"),
        ("APP", "Appearance", "\uE790"),
        ("APP", "Notifications", "\uE91C"),
        ("APP", "Streaming", "\uE714"),
        ("APP", "Storage & Recovery", "\uE8B7"),
        ("APP", "Theme", "\uE771"),
        ("PC & SUPPORT", "PC Check", "\uE9D9"),
        ("PC & SUPPORT", "Health & Setup", "\uE95E"),
        ("PC & SUPPORT", "About", "\uE946")
    };

    public MainWindow()
    {
        InitializeComponent();
        BuildSettingsNavigation();
        InitializeSettings();
        Activated += (_, _) => RefreshGameLoopPresence();
        RefreshGameLoopPresence();
    }

    private void RefreshGameLoopPresence()
    {
        var installed = FindGameLoopInstallPath() is not null;
        GameLoopStatusText.Text = installed ? "GameLoop found" : "Not installed";
        GameLoopStatusDot.Fill = new SolidColorBrush(installed
            ? System.Windows.Media.Color.FromRgb(47, 207, 133)
            : System.Windows.Media.Color.FromRgb(240, 90, 90));
        GameLoopFoundPanel.Visibility = installed ? Visibility.Visible : Visibility.Collapsed;
        GameLoopMissingPanel.Visibility = installed ? Visibility.Collapsed : Visibility.Visible;
    }

    private static string? FindGameLoopInstallPath()
    {
        var candidates = new List<string>();
        AddRegistryInstallPath(candidates, Registry.CurrentUser, @"SOFTWARE\Tencent\GameLoop");
        AddRegistryInstallPath(candidates, Registry.LocalMachine, @"SOFTWARE\Tencent\GameLoop");
        AddRegistryInstallPath(candidates, Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Tencent\GameLoop");
        candidates.AddRange(new[]
        {
            @"C:\GameLoop Beta\GameLoop",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "TxGameAssistant"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "TxGameAssistant"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tencent", "TxGameAssistant"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Tencent", "TxGameAssistant")
        });

        return candidates.FirstOrDefault(HasGameLoopBinaries);
    }

    private static void AddRegistryInstallPath(List<string> candidates, RegistryKey hive, string keyPath)
    {
        try
        {
            using var key = hive.OpenSubKey(keyPath);
            if (key?.GetValue("InstallPath") is string path && !string.IsNullOrWhiteSpace(path))
                candidates.Add(path);
        }
        catch
        {
            // Registry access is optional; well-known install locations are checked too.
        }
    }

    private static bool HasGameLoopBinaries(string root)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return false;
        if (File.Exists(Path.Combine(root, "GameLoopLauncher.exe")) || File.Exists(Path.Combine(root, "GameLoop.exe"))) return true;

        var applicationDirectory = Path.Combine(root, "Application");
        if (!Directory.Exists(applicationDirectory)) return false;
        if (File.Exists(Path.Combine(applicationDirectory, "GameLoop.exe")) ||
            File.Exists(Path.Combine(applicationDirectory, "GameLoopLauncher.exe"))) return true;

        try
        {
            return Directory.EnumerateDirectories(applicationDirectory)
                .Any(versionDirectory => File.Exists(Path.Combine(versionDirectory, "GameLoop.exe")));
        }
        catch
        {
            return false;
        }
    }

    private void GetGameLoop_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://www.gameloop.com/product/gameloop-download") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Couldn't open the GameLoop download page: {ex.Message}", "Simple", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void InitializeSettings()
    {
        _loadingSettings = true;

        try
        {
            if (File.Exists(_settingsPath))
                _savedSettings = JsonSerializer.Deserialize<SettingsSnapshot>(File.ReadAllText(_settingsPath)) ?? new SettingsSnapshot();
        }
        catch
        {
            _savedSettings = new SettingsSnapshot();
        }

        if (string.IsNullOrWhiteSpace(_savedSettings.WindowWidth))
            _savedSettings.WindowWidth = GetSystemMetrics(0).ToString();
        if (string.IsNullOrWhiteSpace(_savedSettings.WindowHeight))
            _savedSettings.WindowHeight = GetSystemMetrics(1).ToString();
        if (string.IsNullOrWhiteSpace(_savedSettings.GameResolution)) _savedSettings.GameResolution = "1080p";
        if (string.IsNullOrWhiteSpace(_savedSettings.RenderDetail)) _savedSettings.RenderDetail = "Smooth";
        if (string.IsNullOrWhiteSpace(_savedSettings.Dpi)) _savedSettings.Dpi = "240";

        WindowWidthInput.Text = _savedSettings.WindowWidth;
        WindowHeightInput.Text = _savedSettings.WindowHeight;
        DpiInput.Text = _savedSettings.Dpi;
        SelectRadio("GameResolution", _savedSettings.GameResolution);
        SelectRadio("RenderDetail", _savedSettings.RenderDetail);
        SetSettingsCategory("Game");
        _loadingSettings = false;
        UpdateSaveBar();
    }

    private void SettingsSearch_TextChanged(object sender, TextChangedEventArgs e) => BuildSettingsNavigation();

    private void SettingsSearch_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) =>
        SettingsSearchHint.Visibility = Visibility.Collapsed;

    private void SettingsSearch_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => BuildSettingsNavigation();

    private void BuildSettingsNavigation()
    {
        if (SettingsNavigationList is null) return;
        SettingsNavigationList.Children.Clear();
        var query = SettingsSearchInput.Text.Trim();
        SettingsSearchHint.Visibility = string.IsNullOrWhiteSpace(query) && !SettingsSearchInput.IsKeyboardFocusWithin
            ? Visibility.Visible
            : Visibility.Collapsed;
        foreach (var group in SettingsSections.GroupBy(section => section.Group))
        {
            var matches = group.Where(section => string.IsNullOrWhiteSpace(query) ||
                section.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                section.Group.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length == 0) continue;

            SettingsNavigationList.Children.Add(new TextBlock
            {
                Text = group.Key,
                Margin = new Thickness(10, 10, 0, 6),
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(137, 145, 155)),
                FontSize = 10,
                FontWeight = FontWeights.SemiBold
            });

            foreach (var section in matches)
            {
                var icon = new TextBlock
                {
                    Text = section.Glyph,
                    FontFamily = new FontFamily("Segoe MDL2 Assets"),
                    Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(190, 198, 207)),
                    Margin = new Thickness(0, 0, 10, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                var label = new TextBlock { Text = section.Name, VerticalAlignment = VerticalAlignment.Center };
                var content = new StackPanel { Orientation = Orientation.Horizontal };
                content.Children.Add(icon);
                content.Children.Add(label);
                var button = new Button
                {
                    Content = content,
                    Tag = section.Name,
                    Background = section.Name == _selectedSettingsSection
                        ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(48, 52, 58))
                        : Brushes.Transparent,
                    Height = 38,
                    Margin = new Thickness(0, 0, 0, 2),
                    Padding = new Thickness(10, 0, 10, 0),
                    Style = (Style)FindResource("SidebarNavigationButtonStyle"),
                    HorizontalContentAlignment = HorizontalAlignment.Left
                };
                button.Click += SettingsNavigationButton_Click;
                SettingsNavigationList.Children.Add(button);
            }
        }
    }

    private void SettingsNavigationButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string section }) SetSettingsCategory(section);
    }

    private void SetSettingsCategory(string section)
    {
        _selectedSettingsSection = section;
        var isGame = section == "Game";
        var isWindow = section == "Window";
        GameSettingsPanel.Visibility = isGame ? Visibility.Visible : Visibility.Collapsed;
        WindowSettingsPanel.Visibility = isWindow ? Visibility.Visible : Visibility.Collapsed;
        SettingsPlaceholderPanel.Visibility = isGame || isWindow ? Visibility.Collapsed : Visibility.Visible;
        SettingsSectionTitle.Text = section;
        SettingsSectionDescription.Text = section switch
        {
            "Game" => "PUBG Mobile resolution and render detail.",
            "Window" => "GameLoop window dimensions and Android display density.",
            _ => $"{section} options for Simple and GameLoop."
        };
        if (!isGame && !isWindow)
        {
            SettingsPlaceholderTitle.Text = $"{section} settings";
            SettingsPlaceholderDescription.Text = "This section is not available in this version.";
        }
        BuildSettingsNavigation();
    }

    private void SettingOption_Changed(object sender, RoutedEventArgs e)
    {
        if (!_loadingSettings) UpdateSaveBar();
    }

    private void WindowSize_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_loadingSettings) UpdateSaveBar();
    }

    private void Dpi_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_loadingSettings) UpdateSaveBar();
    }

    private void SaveSettings_Click(object sender, RoutedEventArgs e)
    {
        if (!TryCreateSettings(out var settings, out var error))
        {
            SettingsValidationText.Text = error;
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_settingsPath)!);
            File.WriteAllText(_settingsPath, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
            _savedSettings = settings;
            SaveSettingsBar.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Couldn't save settings: {ex.Message}", "Simple", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void DiscardSettings_Click(object sender, RoutedEventArgs e)
    {
        _loadingSettings = true;
        WindowWidthInput.Text = _savedSettings.WindowWidth;
        WindowHeightInput.Text = _savedSettings.WindowHeight;
        DpiInput.Text = _savedSettings.Dpi;
        SelectRadio("GameResolution", _savedSettings.GameResolution);
        SelectRadio("RenderDetail", _savedSettings.RenderDetail);
        _loadingSettings = false;
        UpdateSaveBar();
    }

    private void UpdateSaveBar()
    {
        var changed = TryCreateSettings(out var current, out var error) && !SettingsEqual(current, _savedSettings);
        var invalidDirty = !TryCreateSettings(out _, out error) &&
                           (WindowWidthInput.Text != _savedSettings.WindowWidth ||
                            WindowHeightInput.Text != _savedSettings.WindowHeight ||
                            DpiInput.Text != _savedSettings.Dpi);

        SaveSettingsBar.Visibility = changed || invalidDirty ? Visibility.Visible : Visibility.Collapsed;
        SettingsValidationText.Text = invalidDirty ? error : "Unsaved changes";
        if (SaveSettingsBar.Child is DockPanel panel && panel.Children.OfType<Button>().FirstOrDefault() is { } saveButton)
            saveButton.IsEnabled = changed;
    }

    private bool TryCreateSettings(out SettingsSnapshot settings, out string error)
    {
        settings = new SettingsSnapshot();
        error = "";
        var width = WindowWidthInput.Text.Trim();
        var height = WindowHeightInput.Text.Trim();
        var dpi = DpiInput.Text.Trim();
        if (!int.TryParse(width, out var widthValue) || widthValue is < 640 or > 7680)
        {
            error = "Width must be between 640 and 7680 px.";
            return false;
        }
        if (!int.TryParse(height, out var heightValue) || heightValue is < 480 or > 4320)
        {
            error = "Height must be between 480 and 4320 px.";
            return false;
        }
        if (!int.TryParse(dpi, out var dpiValue) || dpiValue is < 120 or > 640)
        {
            error = "DPI must be a whole number from 120 to 640.";
            return false;
        }

        settings = new SettingsSnapshot
        {
            GameResolution = GetSelectedRadio("GameResolution"),
            RenderDetail = GetSelectedRadio("RenderDetail"),
            WindowWidth = widthValue.ToString(),
            WindowHeight = heightValue.ToString(),
            Dpi = dpiValue.ToString()
        };
        return true;
    }

    private static bool SettingsEqual(SettingsSnapshot left, SettingsSnapshot right) =>
        left.GameResolution == right.GameResolution && left.RenderDetail == right.RenderDetail &&
        left.WindowWidth == right.WindowWidth && left.WindowHeight == right.WindowHeight && left.Dpi == right.Dpi;

    private string GetSelectedRadio(string groupName)
    {
        var radios = groupName == "GameResolution"
            ? new[] { Resolution720, Resolution1080, Resolution2K, Resolution4K }
            : new[] { DetailSmooth, DetailBalanced, DetailHD };
        return radios.FirstOrDefault(radio => radio.IsChecked == true)?.Tag?.ToString() ?? "";
    }

    private void SelectRadio(string groupName, string value)
    {
        var radios = groupName == "GameResolution"
            ? new[] { Resolution720, Resolution1080, Resolution2K, Resolution4K }
            : new[] { DetailSmooth, DetailBalanced, DetailHD };
        var radio = radios.FirstOrDefault(item => string.Equals(item.Tag?.ToString(), value, StringComparison.OrdinalIgnoreCase));
        if (radio is not null) radio.IsChecked = true;
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    private sealed class SettingsSnapshot
    {
        public string GameResolution { get; set; } = "1080p";
        public string RenderDetail { get; set; } = "Smooth";
        public string WindowWidth { get; set; } = "";
        public string WindowHeight { get; set; } = "";
        public string Dpi { get; set; } = "240";
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void MaximizeButton_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        MaximizeGlyph.Visibility = WindowState == WindowState.Maximized ? Visibility.Collapsed : Visibility.Visible;
        RestoreGlyph.Visibility = WindowState == WindowState.Maximized ? Visibility.Visible : Visibility.Collapsed;
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void HomeToolbarButton_Click(object sender, RoutedEventArgs e)
    {
        HomeToolbarButton.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(25, 25, 25));
        SettingsToolbarButton.Background = System.Windows.Media.Brushes.Transparent;
        HomePage.Visibility = Visibility.Visible;
        SettingsPage.Visibility = Visibility.Collapsed;
    }

    private void SettingsToolbarButton_Click(object sender, RoutedEventArgs e)
    {
        SettingsToolbarButton.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(25, 25, 25));
        HomeToolbarButton.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Transparent);
        HomePage.Visibility = Visibility.Collapsed;
        SettingsPage.Visibility = Visibility.Visible;
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount > 1 || IsInsideButton(e.OriginalSource as DependencyObject))
            return;

        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            // The mouse may have been released before the drag began.
        }
    }

    private static bool IsInsideButton(DependencyObject? element)
    {
        while (element is not null)
        {
            if (element is ButtonBase)
                return true;

            element = VisualTreeHelper.GetParent(element);
        }

        return false;
    }
}
