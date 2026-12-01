using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ShiKe.Services;
using ShiKe.Host;

namespace ShiKe.Tools.Settings;

public partial class SettingsPage : UserControl
{
    private const string StatisticsUrl = "https://open.cancanneed.top/share/poe-craft-tool-5c9767d3";

    private readonly SettingsTool _tool;
    private readonly Func<IReadOnlyList<string>> _scanProcesses;
    private readonly Func<IReadOnlyList<string>> _scanSounds;
    private readonly Dictionary<string, Button> _hotkeyButtons = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HotkeyMode> _hotkeyModes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _hotkeyValues = new(StringComparer.OrdinalIgnoreCase);
    private string? _capturing;
    private bool _capturedMainKey;
    private bool _refreshing;
    private Window? _ownerWindow;
    private bool _hasActivated;
    private IDisposable? _captureInputMethod;

    private sealed record NamedOption(string Label, string Value)
    {
        public override string ToString() => Label;
    }

    public SettingsPage(SettingsTool tool) : this(tool, tool.GetRunningProcesses, tool.GetSounds) { }

    internal SettingsPage(SettingsTool tool, Func<IReadOnlyList<string>> scanProcesses,
        Func<IReadOnlyList<string>> scanSounds)
    {
        _tool = tool;
        _scanProcesses = scanProcesses;
        _scanSounds = scanSounds;
        InitializeComponent();
        BuildHotkeyRows();
        RefreshFromTool(refreshLists: true);
        Loaded += SettingsPage_Loaded;
    }

    private void BuildHotkeyRows()
    {
        HotkeyRows.ColumnDefinitions.Add(new ColumnDefinition());
        HotkeyRows.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        HotkeyRows.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        foreach (var binding in _tool.EditableHotkeys)
        {
            var row = HotkeyRows.RowDefinitions.Count;
            HotkeyRows.RowDefinitions.Add(new RowDefinition { Height = new GridLength(34) });
            var label = new TextBlock { Text = binding.Name, Style = (Style)FindResource("SettingLabel") };
            var button = new Button { Tag = binding.Id, Style = (Style)FindResource("HotkeyButton") };
            var clear = new Button { Tag = binding.Id, Content = "清空", Style = (Style)FindResource("ClearHotkeyButton") };
            button.Click += BeginHotkeyCapture_Click;
            clear.Click += ClearHotkey_Click;
            foreach (var element in new FrameworkElement[] { label, button, clear })
            {
                Grid.SetRow(element, row);
                HotkeyRows.Children.Add(element);
            }
            Grid.SetColumn(button, 1);
            Grid.SetColumn(clear, 2);
            _hotkeyButtons.Add(binding.Id, button);
            _hotkeyModes.Add(binding.Id, binding.Mode);
        }
    }

    internal void ActivatePage()
    {
        // 首次创建已填充列表；首次激活只恢复当前值，后续再进入仍按原语义重新扫描。
        RefreshFromTool(refreshLists: _hasActivated);
        _hasActivated = true;
        HideResult();
    }

    internal void DeactivatePage()
    {
        CancelCapture(notify: true);
        HideResult();
    }

    private void SettingsPage_Loaded(object sender, RoutedEventArgs e)
    {
        if (_ownerWindow is not null) return;
        _ownerWindow = Window.GetWindow(this);
        if (_ownerWindow is null) return;
        _ownerWindow.Deactivated += (_, _) => CancelCaptureBecauseWindowInactive();
        _ownerWindow.IsVisibleChanged += (_, args) =>
        {
            if (args.NewValue is false) CancelCaptureBecauseWindowInactive();
        };
    }

    private void CancelCaptureBecauseWindowInactive()
    {
        if (!_tool.OwnsHotkeyCapture) return;
        var restoreIssues = CancelCapture();
        if (restoreIssues.Count == 0)
            HideResult();
        else
            ShowResult("热键捕获中断后恢复失败：\n" + string.Join("\n", restoreIssues), success: false);
    }

    internal void RefreshFromTool(bool refreshLists)
    {
        _refreshing = true;
        try
        {
            var draft = _tool.CaptureDraft();
            foreach (var entry in draft.Hotkeys.GetEntries()) SetHotkey(entry.Id, entry.Key);

            if (refreshLists)
            {
                PopulateProcesses(draft.TargetProcess);
                PopulateSounds(draft.SelectedSound);
            }
            else
            {
                SelectOption(ProcessCombo, draft.TargetProcess);
                SelectOption(SoundCombo, draft.SelectedSound);
            }

            AutoDetectCheck.IsChecked = draft.AutoDetectPoe;
            AdminStartupCheck.IsChecked = _tool.AlwaysRequestElevation;
            CraftSoundCheck.IsChecked = draft.CraftSoundEnabled;
            CraftPopupCheck.IsChecked = draft.CraftPopupEnabled;
            ClickerNotificationCheck.IsChecked = draft.ClickerNotificationsEnabled;
            KeyLoopNotificationCheck.IsChecked = draft.KeyLoopNotificationsEnabled;
            if (_capturing is not null) CancelCapture(notify: true);
        }
        finally
        {
            _refreshing = false;
        }
    }

    internal void ShowSoundStatus(SoundPlaybackStatus status)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => ShowSoundStatus(status));
            return;
        }
        ShowResult(status.Message, status.Success);
    }

    private void SetHotkey(string id, string value)
    {
        _hotkeyValues[id] = value;
        _hotkeyButtons[id].Content = HotkeySetting.Display(value);
    }

    private void ClearHotkey_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string id) return;
        var restoreIssues = CancelCapture();
        if (restoreIssues.Count > 0)
        {
            var message = "结束捕获后恢复热键失败：\n" + string.Join("\n", restoreIssues);
            ShowResult(message, success: false);
            ShowFailureDialog(message);
            return;
        }

        var result = _tool.ApplyHotkey(id, string.Empty);
        ShowResult(result.Message, result.Success);
        if (!result.Success)
        {
            RefreshFromTool(refreshLists: false);
            ShowFailureDialog(result.Message);
        }
    }

    private void BeginHotkeyCapture_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string id) return;
        CancelCapture();
        var begin = _tool.BeginHotkeyCapture();
        if (!begin.Success)
        {
            ShowResult(begin.Message, success: false);
            ShowFailureDialog(begin.Message);
            return;
        }
        _capturing = id;
        _capturedMainKey = false;
        _captureInputMethod = KeyboardKeyName.SuspendInputMethod(this);
        button.Content = "请按新热键…";
        button.BorderBrush = Brushes.Orange;
        ShowCaptureStatus();
        if (!Focus()) CancelCapture(notify: true);
    }

    private void Page_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_capturing is null) return;
        var key = ResolveKey(e);
        if (key == Key.Escape)
        {
            var restoreIssues = CancelCapture();
            if (restoreIssues.Count == 0)
                ShowResult("已取消热键修改", success: true);
            else
                ShowResult("取消录入后恢复热键失败：\n" + string.Join("\n", restoreIssues), success: false);
            e.Handled = true;
            return;
        }
        if (IsModifier(key))
        {
            e.Handled = true;
            return;
        }

        if (key == Key.None)
        {
            Diag.Log($"[设置] 按键捕获未解析: raw={e.Key}, ime={e.ImeProcessedKey}, dead={e.DeadCharProcessedKey}, " +
                     $"system={e.SystemKey}, modifiers={Keyboard.Modifiers}");
            ShowResult("输入法仍拦截了这个按键，请切换到英文输入模式后再录制", success: false);
            e.Handled = true;
            return;
        }

        var value = FormatHotkey(key, Keyboard.Modifiers);
        if (key == Key.Oem3 || value is null || e.Key is Key.ImeProcessed or Key.DeadCharProcessed)
        {
            var virtualKey = KeyInterop.VirtualKeyFromKey(key);
            Diag.Log($"[设置] 按键诊断: raw={e.Key}, resolved={key}, vk=0x{virtualKey:X2}, ime={e.ImeProcessedKey}, " +
                     $"modifiers={Keyboard.Modifiers}, system={e.SystemKey}, dead={e.DeadCharProcessedKey}, result={value ?? "(unsupported)"}");
        }
        if (value is null)
        {
            var virtualKey = KeyInterop.VirtualKeyFromKey(key);
            ShowResult($"这个按键暂不支持：{key}（VK 0x{virtualKey:X2}），请换一个按键", success: false);
            e.Handled = true;
            return;
        }

        _capturedMainKey = true;
        CompleteHotkeyCapture(value);
        e.Handled = true;
    }

    /// <summary>
    /// 鼠标侧键不会产生 KeyEventArgs，必须单独从鼠标事件捕获。
    /// 左右中键不参与热键：左键与普通点击、连点器语义冲突，中键留给用户自己的游戏操作。
    /// </summary>
    private void Page_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_capturing is null) return;
        var vk = e.ChangedButton switch
        {
            MouseButton.XButton1 => MouseButtonKey.XButton1,
            MouseButton.XButton2 => MouseButtonKey.XButton2,
            _ => (ushort)0,
        };
        if (vk == 0) return;

        e.Handled = true;
        _capturedMainKey = true;
        CompleteHotkeyCapture(FormatMouseHotkey(vk, Keyboard.Modifiers));
    }

    private void Page_PreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (_capturing is null || _capturedMainKey) return;
        var key = ResolveKey(e);
        if (!IsModifier(key)) return;
        if (_hotkeyModes.GetValueOrDefault(_capturing) != HotkeyMode.Hold)
        {
            ShowResult("这个热键还需要一个主键，例如 Ctrl+F8", success: false);
            e.Handled = true;
            return;
        }

        var value = ModifierName(key);
        if (value is not null)
            CompleteHotkeyCapture(value);
        e.Handled = true;
    }

    private void CompleteHotkeyCapture(string value)
    {
        var id = _capturing!;
        var previousValue = _hotkeyValues.GetValueOrDefault(id, string.Empty);
        var valueChanged = !string.Equals(previousValue, value, StringComparison.OrdinalIgnoreCase);
        _capturing = null;
        RestoreInputMethodAfterCapture();
        _hotkeyValues[id] = value;
        _hotkeyButtons[id].Content = HotkeySetting.Display(value);
        _hotkeyButtons[id].BorderBrush = new SolidColorBrush(Color.FromRgb(0xB9, 0xD0, 0xE2));

        SettingsApplyResult result;
        try
        {
            result = _tool.ApplyHotkey(id, value);
        }
        catch (Exception ex)
        {
            result = SettingsApplyResult.Fail($"热键设置发生异常：{ex.Message}");
        }

        var resumeIssues = _tool.EndHotkeyCapture(
            hotkeysAlreadyRegistered: result.Success && valueChanged);
        if (resumeIssues.Count > 0)
            result = SettingsApplyResult.Fail("热键恢复失败：\n" + string.Join("\n", resumeIssues));

        ShowResult(result.Message, result.Success);
        if (!result.Success)
        {
            RefreshFromTool(refreshLists: false);
            ShowFailureDialog(result.Message);
        }
    }

    private IReadOnlyList<string> CancelCapture(bool notify = false)
    {
        var wasCapturing = _capturing is not null;
        if (wasCapturing && _hotkeyButtons.TryGetValue(_capturing!, out var button))
        {
            button.Content = HotkeySetting.Display(_hotkeyValues.GetValueOrDefault(_capturing!, string.Empty));
            button.BorderBrush = new SolidColorBrush(Color.FromRgb(0xB9, 0xD0, 0xE2));
        }
        _capturing = null;
        _capturedMainKey = false;
        RestoreInputMethodAfterCapture();
        return _tool.EndHotkeyCapture(notify: notify);
    }

    private void RestoreInputMethodAfterCapture()
    {
        _captureInputMethod?.Dispose();
        _captureInputMethod = null;
    }

    private SettingsDraft BuildDraft()
    {
        var current = _tool.CaptureDraft();
        var hotkeys = current.Hotkeys;
        foreach (var (id, value) in _hotkeyValues) hotkeys = hotkeys.WithKey(id, value);
        return current with
        {
            Hotkeys = hotkeys,
            TargetProcess = SelectedValue(ProcessCombo),
            AutoDetectPoe = AutoDetectCheck.IsChecked == true,
            CraftSoundEnabled = CraftSoundCheck.IsChecked == true,
            CraftPopupEnabled = CraftPopupCheck.IsChecked == true,
            SelectedSound = SelectedValue(SoundCombo),
            ClickerNotificationsEnabled = ClickerNotificationCheck.IsChecked == true,
            KeyLoopNotificationsEnabled = KeyLoopNotificationCheck.IsChecked == true,
        };
    }

    private void RealtimeSetting_Changed(object sender, RoutedEventArgs e)
    {
        if (_refreshing) return;
        CancelCapture();
        var result = _tool.ApplyDraft(BuildDraft());
        ShowResult(result.Message, result.Success);
        if (!result.Success)
        {
            RefreshFromTool(refreshLists: false);
            ShowFailureDialog(result.Message);
        }
    }

    private void AdminStartup_Click(object sender, RoutedEventArgs e)
    {
        CancelCapture();
        var enabled = AdminStartupCheck.IsChecked == true;
        try
        {
            _tool.SetAlwaysRequestElevation(enabled);
            ShowResult(enabled ? "下次启动将请求管理员权限" : "已关闭自动提权", success: true);
        }
        catch (StorageException error)
        {
            AdminStartupCheck.IsChecked = _tool.AlwaysRequestElevation;
            ShowResult(error.Message, success: false);
            ShowFailureDialog(error.Message);
        }
    }

    private void RestoreDefaultHotkeys_Click(object sender, RoutedEventArgs e)
    {
        CancelCapture();
        var defaults = _tool.DefaultHotkeys();
        var result = _tool.ApplyDraft(_tool.CaptureDraft() with { Hotkeys = defaults });
        ShowResult(result.Success ? "默认热键已恢复并立即生效" : result.Message, result.Success);
        RefreshFromTool(refreshLists: false);
        if (!result.Success) ShowFailureDialog(result.Message);
    }

    private void RefreshProcesses_Click(object sender, RoutedEventArgs e)
    {
        _refreshing = true;
        try { PopulateProcesses(SelectedValue(ProcessCombo)); }
        finally { _refreshing = false; }
        ShowResult("进程列表已刷新", success: true);
    }

    private void RefreshSounds_Click(object sender, RoutedEventArgs e)
    {
        _refreshing = true;
        try { PopulateSounds(SelectedValue(SoundCombo)); }
        finally { _refreshing = false; }
        ShowResult("音效列表已刷新", success: true);
    }

    private void PreviewSound_Click(object sender, RoutedEventArgs e)
    {
        var result = _tool.PreviewSound(SelectedValue(SoundCombo));
        ShowResult(result.Message, result.Success);
    }

    private void OpenSoundsFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_tool.SoundDirectory);
            Process.Start(new ProcessStartInfo(_tool.SoundDirectory) { UseShellExecute = true });
            ShowResult("已打开音效目录", success: true);
        }
        catch (Exception ex)
        {
            ShowResult($"无法打开音效目录：{ex.Message}", success: false);
        }
    }

    private void OpenStatistics_Click(object sender, RoutedEventArgs e)
    {
        if (!BrowserLauncher.TryOpen(StatisticsUrl, out var error))
            ShowResult(error, success: false);
    }

    private void PopulateProcesses(string selected)
    {
        var values = _scanProcesses().ToList();
        if (!string.IsNullOrWhiteSpace(selected) && !values.Contains(selected, StringComparer.OrdinalIgnoreCase))
            values.Add(selected);
        values.Sort(StringComparer.OrdinalIgnoreCase);
        ProcessCombo.ItemsSource = new[] { new NamedOption("不选择（禁止自动输入）", string.Empty) }
            .Concat(values.Select(value => new NamedOption(value, value)))
            .ToList();
        SelectOption(ProcessCombo, selected);
    }

    private void PopulateSounds(string selected)
    {
        var values = _scanSounds().ToList();
        if (!string.IsNullOrWhiteSpace(selected) && !values.Contains(selected, StringComparer.OrdinalIgnoreCase))
            values.Add(selected);
        values.Sort(StringComparer.OrdinalIgnoreCase);
        SoundCombo.ItemsSource = values.Select(value => new NamedOption(value, value)).ToList();
        SelectOption(SoundCombo, selected);
        if (SoundCombo.SelectedIndex < 0 && SoundCombo.Items.Count > 0)
            SoundCombo.SelectedIndex = 0;
    }

    private static void SelectOption(ComboBox combo, string value)
    {
        var option = combo.Items.Cast<NamedOption>()
            .FirstOrDefault(item => string.Equals(item.Value, value, StringComparison.OrdinalIgnoreCase));
        if (option is not null) combo.SelectedItem = option;
    }

    private static string SelectedValue(ComboBox combo)
        => (combo.SelectedItem as NamedOption)?.Value ?? string.Empty;

    private void ShowResult(string message, bool success)
    {
        ResultPanel.Visibility = Visibility.Visible;
        ResultPanel.Background = new SolidColorBrush(success
            ? Color.FromRgb(0xEA, 0xF6, 0xEF)
            : Color.FromRgb(0xFD, 0xEC, 0xEE));
        ResultPanel.BorderBrush = new SolidColorBrush(success
            ? Color.FromRgb(0xB9, 0xDD, 0xC6)
            : Color.FromRgb(0xEF, 0xB9, 0xC0));
        ResultText.Text = message;
        ResultText.Foreground = new SolidColorBrush(success
            ? Color.FromRgb(0x1B, 0x8A, 0x3E)
            : Color.FromRgb(0xD0, 0x45, 0x55));
    }

    private void ShowCaptureStatus()
    {
        ResultPanel.Visibility = Visibility.Visible;
        ResultPanel.Background = new SolidColorBrush(Color.FromRgb(0xEA, 0xF3, 0xFA));
        ResultPanel.BorderBrush = new SolidColorBrush(Color.FromRgb(0xD4, 0xE4, 0xF0));
        ResultText.Text = "正在捕获热键：键盘键或鼠标侧键（4/5）；更多侧键请在驱动映射为 F13～F24；录制时暂时关闭此页输入法处理；Esc 取消";
        ResultText.Foreground = new SolidColorBrush(Color.FromRgb(0x8B, 0x6B, 0x2D));
    }

    private void HideResult()
    {
        ResultPanel.Visibility = Visibility.Collapsed;
        ResultText.Text = string.Empty;
    }

    private void ShowFailureDialog(string message)
    {
        var owner = Window.GetWindow(this);
        if (owner is null)
            ThemedMessageBox.Show(message, "设置未生效", MessageBoxButton.OK, MessageBoxImage.Warning);
        else
            ThemedMessageBox.Show(owner, message, "设置未生效", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private static Key ResolveKey(KeyEventArgs e) => KeyboardKeyName.Resolve(e);

    private static bool IsModifier(Key key)
        => key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or
            Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin;

    private static string? ModifierName(Key key) => key switch
    {
        Key.LeftCtrl or Key.RightCtrl => "Ctrl",
        Key.LeftAlt or Key.RightAlt => "Alt",
        Key.LeftShift or Key.RightShift => "Shift",
        Key.LWin or Key.RWin => "Win",
        _ => null,
    };

    private static string? FormatHotkey(Key key, ModifierKeys modifiers)
    {
        var main = KeyName(key);
        return main is null ? null : JoinHotkey(main, modifiers);
    }

    /// <summary>鼠标侧键与键盘键共用同一修饰键顺序，同一组合必须得到同一字符串。</summary>
    internal static string FormatMouseHotkey(ushort vk, ModifierKeys modifiers)
        => JoinHotkey(MouseButtonKey.KeyName(vk), modifiers);

    private static string JoinHotkey(string main, ModifierKeys modifiers)
    {
        var parts = new List<string>();
        if ((modifiers & ModifierKeys.Control) != 0) parts.Add("Ctrl");
        if ((modifiers & ModifierKeys.Alt) != 0) parts.Add("Alt");
        if ((modifiers & ModifierKeys.Shift) != 0) parts.Add("Shift");
        if ((modifiers & ModifierKeys.Windows) != 0) parts.Add("Win");
        parts.Add(main);
        return string.Join('+', parts);
    }

    internal static string? KeyName(Key key) => KeyboardKeyName.FromKey(key);
}
