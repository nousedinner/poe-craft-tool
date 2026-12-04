using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ShiKe.Services;
using ShiKe.Themes;

namespace ShiKe.Host;

public partial class MainWindow
{
    private bool _restoringGradientSpeed;

    private void InitializeAppearance()
    {
        ThemeList.ItemsSource = ThemeResources.Presets;
        RestoreSavedTheme();
        GradientSpeed.ValueChanged += GradientSpeed_ValueChanged;
        SourceInitialized += (_, _) => ThemeResources.ApplyCaption(this, _host.Appearance.Theme);
        Deactivated += (_, _) => ThemePopup.IsOpen = false;
    }

    private void ThemeButton_Click(object sender, RoutedEventArgs args)
    {
        if (ThemePopup.IsOpen)
        {
            ThemePopup.IsOpen = false;
            return;
        }
        ThemeList.SelectedItem = _host.Appearance.Theme;
        // 弹出层仅显示选项，键盘焦点留在工具栏按钮，避免来回跳转到弹出层的窗口句柄。
        ThemeButton.Focus();
        ThemePopup.IsOpen = true;
    }

    private void ThemePopup_Closed(object? sender, EventArgs args) => RestoreSavedTheme();

    private void ThemeList_SelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (ThemePopup.IsOpen && ThemeList.SelectedItem is ThemePreset theme)
            ShowTheme(theme);
    }

    private void ThemeButton_PreviewKeyDown(object sender, KeyEventArgs args)
    {
        if (!ThemePopup.IsOpen) return;
        if (args.Key is Key.Up or Key.Down)
        {
            args.Handled = true;
            var step = args.Key == Key.Down ? 1 : -1;
            ThemeList.SelectedIndex = Math.Clamp(ThemeList.SelectedIndex + step, 0, ThemeList.Items.Count - 1);
        }
        else if (args.Key == Key.Escape)
        {
            args.Handled = true;
            CloseThemePicker();
        }
        else if (args.Key == Key.Enter && ThemeList.SelectedItem is ThemePreset theme)
        {
            args.Handled = true;
            ApplySelectedTheme(theme);
        }
        else if (args.Key == Key.Tab) ThemePopup.IsOpen = false;
    }

    private void ThemeList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs args)
    {
        if (args.OriginalSource is not DependencyObject source ||
            ItemsControl.ContainerFromElement(ThemeList, source) is not ListBoxItem { Content: ThemePreset theme })
            return;
        args.Handled = true;
        ApplySelectedTheme(theme);
    }

    private void ApplySelectedTheme(ThemePreset theme)
    {
        try { _host.SaveTheme(theme); }
        catch (StorageException error)
        {
            CloseThemePicker();
            NotificationService.ShowConfigurationError(error.Message, this);
            return;
        }
        CloseThemePicker();
    }

    private void CloseThemePicker()
    {
        ThemePopup.IsOpen = false;
        ThemeButton.Focus();
    }

    private void RestoreSavedTheme()
    {
        var theme = _host.Appearance.Theme;
        ThemeName.Text = theme.Name;
        ShowTheme(theme);
    }

    private void ShowTheme(ThemePreset theme)
    {
        ShowGradientSpeed(_host.Appearance.SpeedFor(theme));
        ThemeResources.Apply(theme);
        ThemeResources.ApplyCaption(this, theme);
    }

    private void ShowGradientSpeed(int speed)
    {
        _restoringGradientSpeed = true;
        try { GradientSpeed.Value = speed; }
        finally { _restoringGradientSpeed = false; }
    }

    private void GradientSpeed_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> args)
    {
        if (_restoringGradientSpeed || ThemePopup.IsOpen) return;
        try { _host.SaveGradientSpeed((int)args.NewValue); }
        catch (StorageException error)
        {
            ShowGradientSpeed(_host.GradientSpeed);
            NotificationService.ShowConfigurationError(error.Message, this);
        }
    }
}
