using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using ShiKe.Services.Updates;
using Screen = System.Windows.Forms.Screen;

internal static class ReleaseNotesHistoryWindowChecks
{
    internal static void Check(Window owner)
    {
        var entry = Find<Button>(owner, "ReleaseNotesHistoryButton");
        var footer = (Grid)entry.Parent;
        var buttons = footer.Children.OfType<Button>().OrderBy(Grid.GetColumn).ToArray();
        Require(buttons.Select(button => (string)button.Content)
                    .SequenceEqual(new[] { "使用说明", "常见问题", "更新公告", "问题反馈" }),
            "主窗口底栏入口顺序错误");
        Require(Find<TextBlock>(owner, "StatusText").ActualWidth > 0 && buttons.All(button =>
            button.IsVisible && button.ActualWidth == 104 &&
            button.TranslatePoint(new Point(button.ActualWidth, 0), footer).X <= footer.ActualWidth),
            "主窗口最小尺寸下须容纳状态和四个完整的入口");

        var inspection = owner.Dispatcher.InvokeAsync(() =>
        {
            var opened = owner.OwnedWindows.OfType<Window>().FirstOrDefault(window => window.IsVisible);
            try
            {
                Require(opened is ReleaseNotesHistoryWindow, "点击更新公告应打开独立的历史窗口");
                CheckDialog(opened!);
            }
            finally
            {
                if (opened?.IsVisible == true) opened.Close();
            }
        }, DispatcherPriority.ApplicationIdle);
        entry.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Require(!inspection.Abort(), "点击更新公告未进入窗口的消息循环");
        inspection.Task.GetAwaiter().GetResult();

        foreach (var button in new[] { "CloseButton", "AcknowledgeButton" })
        {
            var dialog = new ReleaseNotesHistoryWindow(owner) { ShowActivated = false };
            dialog.Show();
            Find<Button>(dialog, button).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Require(!dialog.IsVisible, $"{button} 应关闭历史公告");
        }
    }

    private static void CheckDialog(Window dialog)
    {
        var versions = Find<ListBox>(dialog, "VersionList");
        var body = Find<TextBox>(dialog, "NotesText");
        Require(dialog.Title == "更新公告" && versions.SelectedIndex == 0 &&
                Equals(versions.SelectedItem, $"v{ReleaseNotesContent.CurrentVersion}  当前"),
            "应默认选中并标记当前版本");
        var currentBody = ReleaseNotesContent.Read();
        Require(currentBody?.Length > 0 && body.Text == currentBody, "当前正文应与自动更新公告一致");
        body.Select(0, 4);
        Require(body.IsReadOnly && body.SelectedText.Length == 4 && ApplicationCommands.Copy.CanExecute(null, body),
            "正文应只读、可选择并支持复制");

        var workArea = Screen.FromHandle(new WindowInteropHelper(dialog).Handle).WorkingArea;
        var topLeft = dialog.PointToScreen(new Point(0, 0));
        var bottomRight = dialog.PointToScreen(new Point(dialog.ActualWidth, dialog.ActualHeight));
        Require(topLeft.X >= workArea.Left - 1 && topLeft.Y >= workArea.Top - 1 &&
                bottomRight.X <= workArea.Right + 1 && bottomRight.Y <= workArea.Bottom + 1,
            "历史公告窗口应位于打开它的屏幕工作区内");
        AppearanceChecks.Snapshot(dialog, "历史更新公告.png");

        dialog.Height = Math.Min(dialog.Height, 240);
        dialog.UpdateLayout();
        body.ScrollToEnd();
        dialog.UpdateLayout();
        Require(body.VerticalOffset > 0 && body.Text == currentBody, "工作区高度受限时应能滚动查看完整正文");
        var older = versions.Items.IndexOf("v1.0.60");
        Require(older > 0, "列表应包含 Git 中已有的 v1.0.60 公告");
        versions.SelectedIndex = older;
        dialog.UpdateLayout();
        Require(body.Text.Contains("破碎装备", StringComparison.Ordinal) && body.VerticalOffset == 0,
            "选择旧版本时应切换到其正文开头");
        versions.SelectedIndex = 0;
        Require(body.Text == currentBody, "应能切回当前公告");

        var escape = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(dialog),
            Environment.TickCount, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        body.RaiseEvent(escape);
        Require(escape.Handled && !dialog.IsVisible, "在正文中按 Esc 应关闭窗口");
    }

    private static T Find<T>(FrameworkElement root, string name) where T : class
        => root.FindName(name) as T ?? throw new InvalidOperationException("找不到控件: " + name);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
