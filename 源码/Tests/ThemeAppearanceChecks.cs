using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using ShiKe.Host;
using ShiKe.Services;
using ShiKe.Themes;
using ShiKe.Tools.Craft;
using ShiKe.Tools.Settings;

internal static partial class AppearanceChecks
{
    private static void CheckThemePicker(MainWindow window, ToolHost host, ListBox navigation, CraftPage craft, Border[] panels)
    {
        navigation.SelectedIndex = 0;
        window.Activate();
        Pump();
        var picker = Find<Button>(window, "ThemeButton");
        var name = Find<TextBlock>(window, "ThemeName");
        var list = Find<ListBox>(window, "ThemeList");
        var popup = Find<Popup>(window, "ThemePopup");
        var speed = Find<Slider>(window, "GradientSpeed");
        var initialSpeed = speed.Value;
        var settingsPath = Path.Combine(host.Storage.DataDir, "settings.json");
        var initialSettings = File.ReadAllBytes(settingsPath);
        var initialTool = Find<ContentPresenter>(window, "ToolContent").Content;
        var width = window.Width;
        window.Width = window.MinWidth;
        Pump();
        var pickerBounds = Bounds(picker, window);
        var speedBounds = Bounds(speed, window);
        Require(picker.IsVisible && speed.IsVisible && pickerBounds.Right < speedBounds.Left &&
                pickerBounds.Left >= 0 && speedBounds.Right <= window.ActualWidth,
            "主题必须在最小窗口内出现在流动速度左边");

        OpenPicker();
        Require(Descendants(list).OfType<TextBlock>().Where(label => label.IsVisible).Select(label => label.Text)
                .SequenceEqual(new[] { "拾刻淡彩", "暖白", "石墨深色", "午夜蓝" }),
            "主题菜单应显示四套配色");
        PressPickerKey(picker, Key.Down);
        Require(list.SelectedItem is ThemePreset { Id: "warm" }, "方向键应从当前主题移到下一套");
        CheckRenderedPalette("暖白", "#F8F3E9", "#F3E8D8");
        Require(name.Text == "拾刻淡彩" && speed.Value == 0 && panels.All(panel => !FlowingGradient.IsAnimating(panel)) &&
                File.ReadAllBytes(settingsPath).SequenceEqual(initialSettings),
            "键盘预览应应用静止新配色，按钮和配置保持已确认的主题");
        PressPickerKey(picker, Key.Escape);
        Require(!popup.IsOpen && speed.Value == initialSpeed && File.ReadAllBytes(settingsPath).SequenceEqual(initialSettings),
            "Esc 应取消预览并恢复原速度，且全程不写配置");
        CheckRenderedPalette("拾刻淡彩", "#F7FBFE", "#E7F6FE");

        OpenPicker();
        list.SelectedIndex = 2;
        PressPickerKey(picker, Key.Enter);
        Require(!popup.IsOpen && name.Text == "石墨深色" && host.Appearance.Theme.Id == "graphite" && speed.Value == 0,
            "Enter 应应用并记住石墨深色，初次流动速度为零");
        CheckRenderedPalette("石墨深色", "#1B1E24", "#303847");
        var coordinate = Find<Button>(craft, "ItemCoordButton");
        Require(coordinate.Foreground is SolidColorBrush coordinateColor &&
                coordinateColor.Color == (Color)ColorConverter.ConvertFromString("#8CDBAE"),
            "切换配色必须刷新已经生成的坐标按钮");
        Require(ReferenceEquals(initialTool, Find<ContentPresenter>(window, "ToolContent").Content),
            "切换主题应复用已打开的工具页");
        Snapshot(window, "主题-石墨深色.png");

        speed.Value = 2;
        Pump();
        Require(panels.All(panel => FlowingGradient.IsAnimating(panel) == SystemParameters.ClientAreaAnimation),
            "深色主题可开启流动，并尊重 Windows 的动画设置");
        OpenPicker();
        ClickTheme(3);
        Require(!popup.IsOpen && name.Text == "午夜蓝" && host.Appearance.Theme.Id == "midnight" && speed.Value == 0 &&
                panels.All(panel => !FlowingGradient.IsAnimating(panel)), "鼠标选中午夜蓝应直接应用并暂停流动");
        CheckRenderedPalette("午夜蓝", "#101929", "#243754");
        speed.Value = 1;
        OpenPicker();
        ClickTheme(2);
        Require(speed.Value == 2 && host.GradientSpeed == 2, "切回石墨深色应恢复自己的流动速度");
        CheckRenderedPalette("石墨深色", "#1B1E24", "#303847");
        CheckThemeRestoredFromDisk(host);

        var dialog = new MessageDialog("深色主题提示", "主题测试", MessageBoxButton.OK, MessageBoxImage.Warning,
            MessageBoxResult.OK, false, () => { });
        try
        {
            Require(Find<Border>(dialog, "DialogSurface").Background is LinearGradientBrush dialogSurface &&
                    dialogSurface.GradientStops[0].Color == (Color)ColorConverter.ConvertFromString("#252A33") &&
                    Find<TextBlock>(dialog, "CaptionText").Foreground is SolidColorBrush title &&
                    title.Color == (Color)ColorConverter.ConvertFromString("#EBF0F7"), "提示窗应使用当前主题");
        }
        finally { dialog.Close(); }

        OpenPicker();
        ClickTheme(0);
        Require(name.Text == "拾刻淡彩" && speed.Value == initialSpeed &&
                host.Storage.LoadSettings()["host"]?["gradient_speed"]?.GetValue<int>() == initialSpeed,
            "原淡彩速度应保留在旧字段，换主题不覆盖该速度");
        CheckRenderedPalette("拾刻淡彩", "#F7FBFE", "#E7F6FE");
        window.Width = width;
        Pump();
        Console.WriteLine("INFO 主题回归通过：四套配色、键盘预览与还原、鼠标确认、旧速度和各主题速度、重开窗口");

        void OpenPicker()
        {
            picker.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            Require(popup.IsOpen && list.IsVisible && picker.IsKeyboardFocused,
                $"打开主题菜单应保留工具栏焦点：open={popup.IsOpen}, visible={list.IsVisible}, focused={picker.IsKeyboardFocused}, active={window.IsActive}");
        }

        void ClickTheme(int index)
        {
            var item = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(index);
            var click = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent, Source = item };
            list.RaiseEvent(click);
            Pump();
        }

        void CheckRenderedPalette(string theme, string background, string gradient)
        {
            Require(window.Background is SolidColorBrush surface &&
                    surface.Color == (Color)ColorConverter.ConvertFromString(background) &&
                    panels[0].Background is LinearGradientBrush panel &&
                    panel.GradientStops[0].Color == (Color)ColorConverter.ConvertFromString(gradient),
                $"{theme} 必须同步刷新窗口与流动背景画刷");
        }
    }

    private static void PressPickerKey(Button picker, Key key)
    {
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(picker)!, Environment.TickCount, key)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        picker.RaiseEvent(args);
        Pump();
    }

    private static void CheckThemeRestoredFromDisk(ToolHost currentHost)
    {
        var saved = currentHost.Storage.LoadSettings()["host"];
        var tools = new ToolRegistry();
        var host = new ToolHost(tools);
        var settings = new SettingsTool(new CraftTool(), new ShiKe.Tools.Clicker.ClickerTool(),
            new ShiKe.Tools.KeyLoop.KeyLoopTool(), new ShiKe.Tools.Hideout.HideoutTool());
        settings.Initialize(host);
        settings.LoadSettings(JsonSerializer.SerializeToElement(saved));
        var reopened = new MainWindow(tools, host) { ShowActivated = false, ShowInTaskbar = false };
        try
        {
            Require(Find<TextBlock>(reopened, "ThemeName").Text == "石墨深色" &&
                    Find<Slider>(reopened, "GradientSpeed").Value == 2 &&
                    host.Appearance.SpeedFor(ThemeResources.FromId("midnight")) == 1,
                "重开窗口应恢复上次主题和分别保存的流动速度");
        }
        finally
        {
            reopened.Close();
            host.Hotkeys.UnregisterAll(); host.Sound.Dispose(); host.Notification.Dispose(); host.Network.Dispose();
        }
    }
}
