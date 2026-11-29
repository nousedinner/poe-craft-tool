using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ShiKe.Services.Help;

/// <summary>本地常见问题窗口；只展示静态内容，不联网、不写配置。</summary>
internal partial class FaqWindow : Window
{
    internal bool RenderedOnce { get; private set; }

    internal FaqWindow()
    {
        InitializeComponent();
        DialogSurface.Background = PromptPalette.CreateSurface();
        AcknowledgeButton.Background = PromptPalette.Accent;
        AcknowledgeButton.BorderBrush = PromptPalette.Accent;
        foreach (var section in FaqContent.Sections)
        {
            SectionHost.Children.Add(new TextBlock
            {
                Text = section.Title, FontSize = 14, FontWeight = FontWeights.SemiBold,
                Foreground = PromptPalette.Ink, TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 14, 0, 6),
            });
            SectionHost.Children.Add(new TextBlock
            {
                Text = section.Body, FontSize = 13, Foreground = PromptPalette.Ink,
                TextWrapping = TextWrapping.Wrap, LineHeight = 20,
            });
        }

        var workArea = SystemParameters.WorkArea;
        Width = Math.Min(560, Math.Max(320, workArea.Width - 32));
        MaxHeight = Math.Max(240, workArea.Height - 24);
        FaqScroll.MaxHeight = Math.Max(120, Math.Min(440, workArea.Height - 200));
        ContentRendered += OnContentRendered;
    }

    private void OnContentRendered(object? sender, EventArgs args)
    {
        if (RenderedOnce) return;
        RenderedOnce = true;
        AcknowledgeButton.Focus();
    }

    private void Dismiss_Click(object sender, RoutedEventArgs args) => Close();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs args)
    {
        if (args.Key != Key.Escape) return;
        args.Handled = true;
        Close();
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs args)
    {
        if (args.ChangedButton == MouseButton.Left && args.ButtonState == MouseButtonState.Pressed)
            DragMove();
    }
}
