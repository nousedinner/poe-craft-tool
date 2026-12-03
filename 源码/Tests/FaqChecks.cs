using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using ShiKe.Services.Help;

internal static class FaqChecks
{
    // 由 AppearanceChecks 调用，复用同一个 Application；只做窗口构造与内容断言。
    internal static void Check(Window owner)
    {
        var sections = FaqContent.Sections;
        Require(sections.Length >= 9, "常见问题至少覆盖使用前、复制冲突、破碎模式限制、识别异常、通货、地图、权限和反馈");
        Require(sections.Any(section => section.Body.Contains("AMD", StringComparison.Ordinal) &&
                                         section.Body.Contains("Ctrl+Shift+C", StringComparison.Ordinal)),
            "必须说明 AMD/其他软件快捷键冲突及手动复制验证");
        Require(sections.Any(section => section.Body.Contains("破碎", StringComparison.Ordinal) &&
                                         section.Body.Contains("改造＋增幅＋富豪", StringComparison.Ordinal) &&
                                         section.Body.Contains("重铸为魔法", StringComparison.Ordinal)),
            "必须说明破碎装备的模式 3 回蓝流程");
        Require(sections.Any(section => section.Body.Contains("补丁", StringComparison.Ordinal)),
            "必须说明第三方文本补丁的影响");
        Require(sections.Any(section => section.Body.Contains("可能原因", StringComparison.Ordinal)),
            "不确定的问题也要给出可能原因");
        Require(sections.Any(section => section.Title.Contains("反馈", StringComparison.Ordinal) &&
                                         section.Body.Contains("debug.log", StringComparison.Ordinal) &&
                                         section.Body.Contains("craft-runs", StringComparison.Ordinal)),
            "反馈章节必须教用户提供文本、日志和复现步骤");

        var dialog = new FaqWindow { Owner = owner, ShowActivated = false };
        try
        {
            dialog.Show();
            WaitForRender(dialog);
            Require(dialog.Title == "常见问题" && ReferenceEquals(dialog.Owner, owner), "标题及所属窗口应保持约定");
            var host = Find<StackPanel>(dialog, "SectionHost");
            Require(host.Children.Count == sections.Length * 2, "每个章节必须渲染标题和正文各一段");
            var texts = host.Children.OfType<TextBlock>().Select(block => block.Text).ToList();
            Require(texts.Any(text => text.Contains("怎么反馈才有用", StringComparison.Ordinal)) &&
                    texts.Any(text => text.Contains("debug.log", StringComparison.Ordinal)) &&
                    texts.Any(text => text.Contains("可能原因", StringComparison.Ordinal)),
                "窗口应真实渲染反馈方法与可能原因");
            var button = Find<Button>(dialog, "AcknowledgeButton");
            Require(Equals(button.Content, "知道了") && button.IsDefault && button.IsCancel,
                "唯一按钮应同时提供默认与取消语义");
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Require(!dialog.IsVisible, "点击知道了应关闭常见问题窗口");
        }
        finally
        {
            if (dialog.IsVisible) dialog.Close();
        }

        var faqButton = Find<Button>(owner, "FaqButton");
        Require(Equals(faqButton.Content, "常见问题") && faqButton.IsVisible, "底栏必须有常见问题入口");
    }

    private static void WaitForRender(FaqWindow dialog)
    {
        var frame = new DispatcherFrame();
        var deadline = DateTime.UtcNow.AddSeconds(2);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(10) };
        timer.Tick += (_, _) => { if (dialog.RenderedOnce || DateTime.UtcNow >= deadline) frame.Continue = false; };
        timer.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { timer.Stop(); }
        Require(dialog.RenderedOnce && dialog.IsVisible, "常见问题窗口没有完成真实内容显示");
        Pump();
    }

    private static T Find<T>(FrameworkElement root, string name) where T : class
        => root.FindName(name) as T ?? throw new InvalidOperationException("找不到控件: " + name);

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
