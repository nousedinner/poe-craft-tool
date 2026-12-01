using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Screen = System.Windows.Forms.Screen;

namespace ShiKe.Services.Updates;

internal partial class ReleaseNotesHistoryWindow : Window
{
    private readonly IReadOnlyList<KeyValuePair<Version, string>> _notes;

    internal ReleaseNotesHistoryWindow(Window owner)
    {
        using var stream = typeof(Bootstrapper).Assembly.GetManifestResourceStream("ShiKe.ReleaseNotesHistory.txt")
            ?? throw new InvalidDataException("缺少内置历史公告。");
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: false);
        _notes = ReleaseNotesFormat.ParseHistory(reader.ReadToEnd());

        InitializeComponent();
        Owner = owner;
        DialogSurface.Background = PromptPalette.CreateSurface();
        AcknowledgeButton.Background = PromptPalette.Accent;
        AcknowledgeButton.BorderBrush = PromptPalette.Accent;

        var workArea = Screen.FromHandle(new WindowInteropHelper(owner).Handle).WorkingArea;
        var dpi = VisualTreeHelper.GetDpi(owner);
        Width = Math.Min(Width, workArea.Width / dpi.DpiScaleX);
        Height = Math.Min(Height, workArea.Height / dpi.DpiScaleY);

        var currentVersion = ReleaseNotesContent.CurrentVersion;
        VersionList.ItemsSource = _notes.Select(note =>
            note.Key.ToString() == currentVersion ? $"v{note.Key}  当前" : $"v{note.Key}").ToArray();
        VersionList.SelectedIndex = 0;
        Loaded += (_, _) => VersionList.Focus();
    }

    private void VersionList_SelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        var index = VersionList.SelectedIndex;
        NotesText.Text = index >= 0 ? _notes[index].Value : "";
        NotesText.ScrollToHome();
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
