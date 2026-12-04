using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ShiKe.Themes;

/// <summary>只移动背景画刷；0 关闭，页面离开、窗口隐藏/最小化时暂停，不干扰工具任务。</summary>
public static class FlowingGradient
{
    public static readonly DependencyProperty SpeedProperty = DependencyProperty.RegisterAttached(
        "Speed", typeof(double), typeof(FlowingGradient),
        new FrameworkPropertyMetadata(2d, FrameworkPropertyMetadataOptions.Inherits, OnSpeedChanged),
        value => value is double speed && double.IsFinite(speed) && speed is >= 0 and <= 5);

    public static readonly DependencyProperty FlowProperty = DependencyProperty.RegisterAttached(
        "Flow", typeof(bool), typeof(FlowingGradient), new PropertyMetadata(false, OnFlowChanged));

    public static readonly DependencyProperty PaletteBrushProperty = DependencyProperty.RegisterAttached(
        "PaletteBrush", typeof(LinearGradientBrush), typeof(FlowingGradient), new PropertyMetadata(null, OnPaletteBrushChanged));

    private static readonly DependencyProperty StateProperty = DependencyProperty.RegisterAttached(
        "State", typeof(MotionState), typeof(FlowingGradient));

    public static double GetSpeed(DependencyObject element) => (double)element.GetValue(SpeedProperty);
    public static void SetSpeed(DependencyObject element, double value) => element.SetValue(SpeedProperty, value);
    public static bool GetFlow(DependencyObject element) => (bool)element.GetValue(FlowProperty);
    public static void SetFlow(DependencyObject element, bool value) => element.SetValue(FlowProperty, value);
    public static LinearGradientBrush? GetPaletteBrush(DependencyObject element) => (LinearGradientBrush?)element.GetValue(PaletteBrushProperty);
    public static void SetPaletteBrush(DependencyObject element, LinearGradientBrush? value) => element.SetValue(PaletteBrushProperty, value);

    private static void OnSpeedChanged(DependencyObject element, DependencyPropertyChangedEventArgs args)
        => (element.GetValue(StateProperty) as MotionState)?.Update();

    private static void OnPaletteBrushChanged(DependencyObject element, DependencyPropertyChangedEventArgs args)
        => (element.GetValue(StateProperty) as MotionState)?.RefreshPalette();

    private static void OnFlowChanged(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (element is not Border border) return;
        if ((bool)args.NewValue)
        {
            var state = new MotionState(border);
            border.SetValue(StateProperty, state);
            state.Attach();
        }
        else if (border.GetValue(StateProperty) is MotionState state)
        {
            state.Detach();
            border.ClearValue(StateProperty);
        }
    }

    internal static bool IsAnimating(Border border)
        => border.GetValue(StateProperty) is MotionState { Running: true };

    private sealed class MotionState(Border border)
    {
        private Window? _window;
        private LinearGradientBrush? _brush;
        private LinearGradientBrush? _original;
        private AnimationClock? _start;
        private AnimationClock? _end;
        public bool Running { get; private set; }

        public void Attach()
        {
            border.Loaded += OnLoaded;
            border.Unloaded += OnUnloaded;
            border.IsVisibleChanged += OnVisibilityChanged;
            if (border.IsLoaded) Load();
        }

        public void Detach()
        {
            Unload();
            border.Loaded -= OnLoaded;
            border.Unloaded -= OnUnloaded;
            border.IsVisibleChanged -= OnVisibilityChanged;
            ReleaseClocks();
            if (_original is not null) border.Background = _original;
        }

        private void OnLoaded(object sender, RoutedEventArgs args) => Load();
        private void OnUnloaded(object sender, RoutedEventArgs args) => Unload();
        private void OnVisibilityChanged(object sender, DependencyPropertyChangedEventArgs args) => Update();
        private void OnWindowChanged(object? sender, EventArgs args) => Update();
        private void OnSystemChanged(object? sender, PropertyChangedEventArgs args) => Update();

        private void Load()
        {
            var window = Window.GetWindow(border);
            if (_window != window)
            {
                Unload();
                _window = window;
                if (_window is not null)
                {
                    _window.StateChanged += OnWindowChanged;
                    SystemParameters.StaticPropertyChanged += OnSystemChanged;
                }
            }
            RefreshPalette();
        }

        public void RefreshPalette()
        {
            if (!border.IsLoaded) return;
            var source = GetPaletteBrush(border) ?? _original ?? border.Background as LinearGradientBrush;
            if (source is not null && !ReferenceEquals(source, _original))
            {
                ReleaseClocks();
                _original = source;
                _brush = source.Clone(); // 每块面板拥有独立画刷，不动画共享资源。
                border.Background = _brush;
            }
            Update();
        }

        private static AnimationClock MakeClock(Point from, Point to)
        {
            var animation = new PointAnimation(from, to, TimeSpan.FromSeconds(24))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
            };
            Timeline.SetDesiredFrameRate(animation, 15);
            var clock = (AnimationClock)animation.CreateClock(true);
            clock.Controller?.Pause();
            return clock;
        }

        private void Unload()
        {
            Pause();
            if (_window is null) return;
            _window.StateChanged -= OnWindowChanged;
            SystemParameters.StaticPropertyChanged -= OnSystemChanged;
            _window = null;
        }

        public void Update()
        {
            var speed = GetSpeed(border);
            var shouldRun = border.IsLoaded && border.IsVisible && speed > 0 &&
                            SystemParameters.ClientAreaAnimation &&
                            _window is { IsVisible: true, WindowState: not WindowState.Minimized };
            if (shouldRun && _brush is not null)
            {
                if (_start is null)
                {
                    _start = MakeClock(_brush.StartPoint - new Vector(.25, .2), _brush.StartPoint + new Vector(.65, .5));
                    _end = MakeClock(_brush.EndPoint - new Vector(.25, .2), _brush.EndPoint + new Vector(.65, .5));
                    _brush.ApplyAnimationClock(LinearGradientBrush.StartPointProperty, _start);
                    _brush.ApplyAnimationClock(LinearGradientBrush.EndPointProperty, _end);
                }
                _start.Controller!.SpeedRatio = speed;
                _end!.Controller!.SpeedRatio = speed;
                if (!Running)
                {
                    _start.Controller.Resume();
                    _end.Controller.Resume();
                }
                Running = true;
            }
            else if (!shouldRun) Pause();
        }

        private void Pause()
        {
            _start?.Controller?.Pause();
            _end?.Controller?.Pause();
            Running = false;
        }

        private void ReleaseClocks()
        {
            if (_start is null) return;
            _start.Controller?.Remove();
            _end?.Controller?.Remove();
            _brush?.ApplyAnimationClock(LinearGradientBrush.StartPointProperty, null);
            _brush?.ApplyAnimationClock(LinearGradientBrush.EndPointProperty, null);
            _start = null;
            _end = null;
            Running = false;
        }
    }
}
