using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using ShiKe.Services;
using ShiKe.Presentation;

namespace ShiKe.Tools.KeyLoop;

public partial class KeyLoopPage : UserControl
{
    private sealed class SlotRow
    {
        public required Border Root { get; init; }
        public required ToggleButton Enabled { get; init; }
        public required Button KeyButton { get; init; }
        public required TextBox Delay { get; init; }
        public required TextBlock Count { get; init; }
    }

    private readonly KeyLoopTool _tool;
    private readonly LatestPageState<KeyLoopStatus> _statusPresentation;
    private readonly List<SlotRow> _rows = [];
    private int? _captureIndex;
    private IDisposable? _captureInputMethod;
    private bool _allSlotsShown;
    private bool _loading = true;
    private Window? _ownerWindow;

    public KeyLoopPage(KeyLoopTool tool)
    {
        _tool = tool;
        InitializeComponent();
        _statusPresentation = new LatestPageState<KeyLoopStatus>(this, ApplyStatus);
        EnableToolSwitch.IsChecked = tool.IsEnabled;
        RefreshSettingsPresentation();
        BuildRows();
        var initialStatus = new KeyLoopStatus(tool.IsRunning, Enumerable.Repeat(0, KeyLoopEngine.MaxSlots).ToArray(),
            tool.IsRunning ? "按键循环运行中..." : "按键循环就绪");
        ApplyStatus(initialStatus);
        PublishStatus(initialStatus);
        _loading = false;
        RefreshEnabledPresentation();
        tool.StatusUpdated += PublishStatus;
        _statusPresentation.Disposed += () => tool.StatusUpdated -= PublishStatus;
        Loaded += Page_Loaded;
        Unloaded += Page_Unloaded;
        IsKeyboardFocusWithinChanged += (_, args) =>
        {
            if (args.NewValue is false && _captureIndex is not null) CancelCapture(interactive: false);
        };
    }

    internal void PublishStatus(KeyLoopStatus status) => _statusPresentation.Publish(status);
    internal int StatusRenderCount => _statusPresentation.RenderedCount;
    internal int StatusPostCount => _statusPresentation.PostedCount;

    private void BuildRows()
    {
        for (var index = 0; index < KeyLoopEngine.MaxSlots; index++)
        {
            var capturedIndex = index;
            var slot = _tool.Slots[index];
            var enabled = new ToggleButton
            {
                IsChecked = slot.Enabled,
                Style = (Style)FindResource("ModernSwitchStyle"),
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "启用此槽位",
            };
            var keyButton = new Button
            {
                Content = string.IsNullOrWhiteSpace(slot.Key) ? "点击设置" : HotkeySetting.Display(slot.Key),
                Width = 140,
                Height = 27,
                Padding = new Thickness(5, 2, 5, 2),
                Margin = new Thickness(10, 0, 8, 0),
                Cursor = Cursors.Hand,
            };
            keyButton.SetResourceReference(Control.BackgroundProperty, "CardBackground");
            keyButton.SetResourceReference(Control.BorderBrushProperty, "CardBorder");
            keyButton.SetResourceReference(Control.ForegroundProperty, "AccentText");
            var clearButton = new Button
            {
                Content = "×",
                Width = 25,
                Height = 25,
                Padding = new Thickness(2),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
            };
            clearButton.SetResourceReference(Control.ForegroundProperty, "DangerActionText");
            var delay = new TextBox
            {
                Text = slot.DelaySeconds.ToString(CultureInfo.InvariantCulture),
                Width = 70,
                Height = 27,
                Margin = new Thickness(8, 0, 4, 0),
                Padding = new Thickness(4, 2, 4, 2),
                VerticalContentAlignment = VerticalAlignment.Center,
            };
            var count = new TextBlock
            {
                Text = "0",
                Width = 42,
                TextAlignment = TextAlignment.Right,
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center,
            };
            count.SetResourceReference(TextBlock.ForegroundProperty, "KeyLoopBadgeText");

            var row = new Grid();
            foreach (var width in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto, GridLength.Auto,
                         GridLength.Auto, GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star),
                         GridLength.Auto, GridLength.Auto })
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
            var indexLabel = new TextBlock
            {
                Text = $"#{index + 1}", Width = 28,
                VerticalAlignment = VerticalAlignment.Center,
            };
            indexLabel.SetResourceReference(TextBlock.ForegroundProperty, "KeyLoopIndexText");
            UIElement[] cells = [indexLabel, enabled, keyButton, clearButton,
                SlotLabel("间隔", 10), delay, SlotLabel("秒", 0), new Border(), SlotLabel("次数", 14), count];
            for (var column = 0; column < cells.Length; column++)
            {
                Grid.SetColumn(cells[column], column);
                row.Children.Add(cells[column]);
            }

            var root = new Border
            {
                Child = row,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 2, 10, 2),
                Margin = new Thickness(0, 0, 0, 4),
                Visibility = index < 5 ? Visibility.Visible : Visibility.Collapsed,
            };
            root.SetResourceReference(Border.BackgroundProperty, "CardBackground");
            root.SetResourceReference(Border.BorderBrushProperty, "CardBorder");
            SlotPanel.Children.Add(root);
            _rows.Add(new SlotRow { Root = root, Enabled = enabled, KeyButton = keyButton, Delay = delay, Count = count });

            enabled.Checked += (_, _) => ChangeSlotEnabled(capturedIndex, true);
            enabled.Unchecked += (_, _) => ChangeSlotEnabled(capturedIndex, false);
            keyButton.Click += (_, _) => StartCapture(capturedIndex);
            clearButton.Click += (_, _) => ClearKey(capturedIndex);
            delay.TextChanged += (_, _) => SynchronizeDelay(capturedIndex);
            delay.LostFocus += (_, _) => CommitDelay(capturedIndex);
            delay.PreviewKeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter) return;
                CommitDelay(capturedIndex);
                Keyboard.ClearFocus();
                e.Handled = true;
            };
        }
    }

    private static TextBlock SlotLabel(string text, double leftMargin)
    {
        var label = new TextBlock
        {
            Text = text,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(leftMargin, 0, 0, 0),
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        return label;
    }

    internal void RefreshSettingsPresentation()
    {
        HotkeyText.Text = $"{HotkeySetting.Display(_tool.Hotkey)} 开始 / 停止已启用的槽位";
    }

    internal void RefreshEnabledPresentation()
    {
        _loading = true;
        try
        {
            EnableToolSwitch.IsChecked = _tool.IsEnabled;
            if (!_tool.IsEnabled && !_tool.IsRunning) StatusText.Text = "功能已停用";
            else if (_tool.IsEnabled && !_tool.IsRunning && StatusText.Text == "功能已停用") StatusText.Text = "按键循环就绪";
        }
        finally
        {
            _loading = false;
        }
    }

    private void EnableToolSwitch_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var result = _tool.SetEnabled(EnableToolSwitch.IsChecked == true);
        if (result.Success) return;
        RefreshEnabledPresentation();
        var owner = Window.GetWindow(this);
        if (owner is null)
            ThemedMessageBox.Show(result.Message, "无法修改启用状态", MessageBoxButton.OK, MessageBoxImage.Warning);
        else
            ThemedMessageBox.Show(owner, result.Message, "无法修改启用状态", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void ChangeSlotEnabled(int index, bool enabled)
    {
        if (_loading) return;
        var slotSwitch = _rows[index].Enabled;
        string? conflict;
        try { conflict = _tool.UpdateSlot(index, enabled: enabled); }
        finally
        {
            _loading = true;
            try { slotSwitch.IsChecked = _tool.Slots[index].Enabled; }
            finally { _loading = false; }
        }
        if (conflict is not null) ShowWarning(conflict);
    }

    private void StartCapture(int index)
    {
        if (_tool.IsRunning)
        {
            // 静默返回会让用户以为按钮坏了；拒绝必须给理由（与工具启动被拒的处理一致）。
            ShowWarning("按键循环正在运行，请先停止后再设置槽位按键。");
            return;
        }
        // 录制会注销全部全局热键，所以必须先确认没有别的工具在跑——否则洗装的停止热键、连点器的热键都会失效。
        if (_tool.TryBeginSlotCapture() is { } refusal)
        {
            ShowWarning(refusal);
            return;
        }

        if (_captureIndex is { } previous && previous != index)
            RefreshKeyButton(previous);
        RestoreInputMethodAfterCapture();
        _captureIndex = index;
        var button = _rows[index].KeyButton;
        button.Content = "按下按键或侧键（Esc 取消）";
        _captureInputMethod = KeyboardKeyName.SuspendInputMethod(button);
        if (button.Focus()) ShowCaptureHint(index);
        else CancelCapture();
    }

    /// <summary>录制期间热键是暂停的，状态必须一直可见，不能只靠按钮文字暗示。</summary>
    private void ShowCaptureHint(int index)
    {
        CaptureHint.Text = $"正在录制槽位 #{index + 1}：按 Esc 取消；全局热键已暂停";
        CaptureHint.Visibility = Visibility.Visible;
    }

    private void HideCaptureHint() => CaptureHint.Visibility = Visibility.Collapsed;

    private void ClearKey(int index)
    {
        if (_tool.IsRunning) return;
        // 统一结束当前录制；如果正在录制其他行，也要恢复那一行的按钮显示。
        CancelCapture(interactive: false);
        _tool.UpdateSlot(index, key: string.Empty);
        RefreshKeyButton(index);
    }

    /// <summary>放弃本次录制，保留原键位并立即恢复全局热键。</summary>
    private void CancelCapture(bool interactive = true)
    {
        HideCaptureHint();
        if (_captureIndex is { } index)
        {
            _captureIndex = null;
            RefreshKeyButton(index);
        }
        RestoreInputMethodAfterCapture();
        // 即使没有待提交的录制，也要兜一次：保存异常可能让热键还停在暂停状态。
        // 交互路径自己弹对话框，其余路径交给工具的默认通知。
        var issues = _tool.EndSlotCapture(notify: !interactive);
        if (interactive && issues.Count > 0) ShowWarning(RestoreFailureMessage(issues), "热键恢复失败");
    }

    private void Page_Loaded(object sender, RoutedEventArgs e)
    {
        if (_ownerWindow is not null) return;
        _ownerWindow = Window.GetWindow(this);
        if (_ownerWindow is null) return;
        // 窗口失焦（例如切回游戏）时结束录制并恢复热键，避免热键长时间处于暂停状态。
        _ownerWindow.Deactivated += (_, _) => CancelCapture(interactive: false);
        _ownerWindow.IsVisibleChanged += (_, args) =>
        {
            if (args.NewValue is false) CancelCapture(interactive: false);
        };
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e) => CancelCapture(interactive: false);

    private void Page_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_captureIndex is not { } index) return;
        var key = KeyboardKeyName.Resolve(e);
        e.Handled = true;
        if (key == Key.Escape)
        {
            CancelCapture();
            return;
        }

        var name = KeyToName(key);
        if (name is null)
        {
            CaptureHint.Text = key == Key.None
                ? "请切换英文输入模式后重试，按 Esc 可取消录制"
                : $"暂不支持 {key}，请换一个键，按 Esc 可取消录制";
            return;
        }

        CommitCapturedKey(index, name);
    }

    /// <summary>
    /// 鼠标侧键不会产生 KeyEventArgs，需要单独从鼠标事件录制。
    /// 槽位记录的是“替用户按下的键”，因此侧键槽位在运行时由输入层真实模拟 XBUTTON，
    /// 与全局热键的“监听侧键”是两条不同的路径。
    /// </summary>
    private void Page_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_captureIndex is not { } index) return;
        var vk = e.ChangedButton switch
        {
            MouseButton.XButton1 => MouseButtonKey.XButton1,
            MouseButton.XButton2 => MouseButtonKey.XButton2,
            _ => (ushort)0,
        };
        if (vk == 0) return;

        e.Handled = true;
        CommitCapturedKey(index, MouseButtonKey.KeyName(vk));
    }

    private void CommitCapturedKey(int index, string name)
    {
        _captureIndex = null;
        HideCaptureHint();
        RestoreInputMethodAfterCapture();
        string? conflict = null;
        IReadOnlyList<string> restoreIssues;
        try { conflict = _tool.UpdateSlot(index, key: name); }
        finally
        {
            restoreIssues = _tool.EndSlotCapture(notify: conflict is null);
            RefreshKeyButton(index);
        }
        if (conflict is not null)
            ShowWarning(restoreIssues.Count == 0 ? conflict : conflict + "\n\n" + RestoreFailureMessage(restoreIssues));
    }

    private static string RestoreFailureMessage(IReadOnlyList<string> issues)
        => "热键恢复失败：\n" + string.Join("\n", issues);

    private void RestoreInputMethodAfterCapture()
    {
        _captureInputMethod?.Dispose();
        _captureInputMethod = null;
    }

    private void ShowWarning(string message, string title = "按键冲突")
    {
        var owner = Window.GetWindow(this);
        if (owner is null)
            ThemedMessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
        else
            ThemedMessageBox.Show(owner, message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void RefreshKeyButton(int index)
    {
        var key = _tool.Slots[index].Key;
        _rows[index].KeyButton.Content = string.IsNullOrWhiteSpace(key) ? "点击设置" : HotkeySetting.Display(key);
    }

    private void CommitDelay(int index)
    {
        var row = _rows[index];
        if (!TryParseDelay(row.Delay.Text, out var seconds))
            seconds = _tool.Slots[index].DelaySeconds;
        seconds = Math.Clamp(seconds, 0.1, 999.0);
        _tool.Slots[index].DelaySeconds = seconds;
        row.Delay.Text = seconds.ToString(CultureInfo.InvariantCulture);
        _tool.SaveSettingsToStorage();
    }

    // 编辑值进入工具的配置状态；仍只在原来的提交/切页/退出时机落盘。
    private void SynchronizeDelay(int index)
    {
        if (_loading) return;
        if (TryParseDelay(_rows[index].Delay.Text, out var seconds))
            _tool.Slots[index].DelaySeconds = Math.Clamp(seconds, 0.1, 999.0);
    }

    internal static bool TryParseDelay(string text, out double seconds)
        => (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out seconds) ||
            double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out seconds)) &&
           double.IsFinite(seconds);

    internal static string? KeyToName(Key key) => KeyboardKeyName.FromKey(key, lowercase: true);

    private void MoreButton_Click(object sender, RoutedEventArgs e)
    {
        _allSlotsShown = !_allSlotsShown;
        for (var index = 5; index < _rows.Count; index++)
            _rows[index].Root.Visibility = _allSlotsShown ? Visibility.Visible : Visibility.Collapsed;
        MoreButton.Content = _allSlotsShown ? "▲ 收起 (10/10)" : "▼ 加载更多 (5/10)";
    }

    private void ApplyStatus(KeyLoopStatus status)
    {
        StatusText.Text = !_tool.IsEnabled && !status.Running ? "功能已停用" : status.Text;
        StatusDot.SetResourceReference(TextBlock.ForegroundProperty, status.Running ? "SuccessGreen" : "StatusIdle");
        for (var index = 0; index < _rows.Count; index++)
        {
            _rows[index].Count.Text = index < status.PressCounts.Count ? status.PressCounts[index].ToString() : "0";
            _rows[index].Enabled.IsEnabled = !status.Running;
            _rows[index].KeyButton.IsEnabled = !status.Running;
            _rows[index].Delay.IsEnabled = !status.Running;
        }
    }
}
