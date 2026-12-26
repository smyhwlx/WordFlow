using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using WordFlow.App.ViewModels;
using WordFlow.Application.Shortcuts;

namespace WordFlow.App.Views;

public partial class ControlCenterWindow : Window
{
    private const int WmNcHitTest = 0x0084;
    private readonly ControlCenterViewModel viewModel;
    private HwndSource? windowSource;
    public bool PermitClose { get; set; }

    public ControlCenterWindow(ControlCenterViewModel viewModel)
    {
        this.viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        DataContext = viewModel;
        viewModel.Theme.Feedback += ThemeFeedback;
        viewModel.PropertyChanged += ViewModelPropertyChanged;
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) Dispatcher.InvokeAsync(RefreshDifficultIfVisible);
        };
        PreviewKeyDown += (_, args) =>
        {
            if (DifficultPage.IsVisible && viewModel.Difficult?.Practicing == true)
            {
                var key = args.Key == Key.System ? args.SystemKey : args.Key;
                if (viewModel.Shortcuts.MatchFocused(WpfShortcutChordCapture.FromKey(key, Keyboard.Modifiers)) is { } action)
                {
                    args.Handled = true;
                    if (!args.IsRepeat) DifficultPage.HandleShortcut(action);
                }
                else DifficultPage.HandlePracticeKey(args);
            }
        };
        ApplyWindowStateVisuals();
    }

    public event EventHandler? AlwaysOnTopChanged;

    public void OpenDashboard()
    {
        if (DashboardNav.IsChecked == true) SelectPage("Dashboard");
        else DashboardNav.IsChecked = true;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        windowSource = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        windowSource?.AddHook(WindowMessageHook);
    }

    private void OpenDifficult_Click(object sender, RoutedEventArgs e) => DifficultNav.IsChecked = true;

    private void RefreshDifficultIfVisible()
    {
        if (IsVisible && (DifficultPage.Visibility == Visibility.Visible || DashboardPage.Visibility == Visibility.Visible) && viewModel.Difficult is { } words)
            _ = words.RefreshAsync();
    }

    internal bool TryPracticeShortcut(ShortcutAction action)
    {
        if (!DifficultPage.IsVisible) return false;
        // A repeated key at the end of a round must not rate the next regular card.
        if (viewModel.Difficult?.Practicing != true) return IsActive;
        // Never let a practice keystroke grade the floating card behind this window.
        if (IsActive && WindowState != WindowState.Minimized) DifficultPage.HandleShortcut(action);
        return true;
    }

    private void Navigation_Click(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || DashboardPage is null) return;
        if (sender is RadioButton { Tag: string page }) SelectPage(page);
    }

    private async void SelectPage(string page)
    {
        viewModel.DismissSuggestions(confusable: false);
        viewModel.DismissSuggestions(confusable: true);
        DashboardPage.Visibility = page == "Dashboard" ? Visibility.Visible : Visibility.Collapsed;
        VocabularyPage.Visibility = page == "Vocabulary" ? Visibility.Visible : Visibility.Collapsed;
        ConfusablesPage.Visibility = page == "Confusables" ? Visibility.Visible : Visibility.Collapsed;
        DifficultPage.Visibility = page == "Difficult" ? Visibility.Visible : Visibility.Collapsed;
        SlashedPage.Visibility = page == "Slashed" ? Visibility.Visible : Visibility.Collapsed;
        StatisticsPage.Visibility = page == "Statistics" ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = page == "Settings" ? Visibility.Visible : Visibility.Collapsed;

        Controls.Motion.Enter(PageContent);
        (PageTitle.Text, PageSubtitle.Text) = page switch
        {
            "Vocabulary" => ("词汇库", "搜索、筛选并查看本机 IELTS 词条"),
            "Confusables" => ("易混词", "对照拼写、发音和释义，分清容易混淆的词"),
            "Difficult" => ("困难词库", "根据你的学习记录自动整理，优先练习反复忘记的词"),
            "Slashed" => ("已斩词汇", "取消斩词后可继续复习，原有记录会保留"),
            "Statistics" => ("学习统计", "查看最近七天的学习次数与累计进度"),
            "Settings" => ("设置", "学习、快捷键、悬浮卡、发音、数据与 FSRS"),
            _ => ("今日学习", "今日进度与复习安排"),
        };
        try
        {
            if (page is "Vocabulary" or "Confusables") _ = viewModel.PrepareVocabularyAsync();
            if (page == "Difficult") RefreshDifficultIfVisible();
            else if (page == "Slashed") await viewModel.LoadSlashedPageAsync();
            else if (page is "Dashboard" or "Statistics") await viewModel.RefreshProgressAsync();
        }
        catch (Exception ex) { ShowPageError(ex); }
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void MaximizeRestore_Click(object sender, RoutedEventArgs e) => ToggleMaximizeRestore();

    private void Close_Click(object sender, RoutedEventArgs e) => Hide();

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (e.ClickCount == 2)
        {
            ToggleMaximizeRestore();
            e.Handled = true;
            return;
        }

        if (WindowState == WindowState.Maximized) RestoreForDrag(e);
        try { DragMove(); }
        catch (InvalidOperationException) { }
    }

    private void ToggleMaximizeRestore() =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void RestoreForDrag(MouseButtonEventArgs e)
    {
        Point pointer = e.GetPosition(this);
        double horizontalRatio = ActualWidth <= 0 ? 0.5 : Math.Clamp(pointer.X / ActualWidth, 0.0, 1.0);
        Point screenPixels = PointToScreen(pointer);
        var source = PresentationSource.FromVisual(this);
        Point screen = source?.CompositionTarget is { } target
            ? target.TransformFromDevice.Transform(screenPixels)
            : screenPixels;
        double restoredWidth = RestoreBounds.Width > 0 ? RestoreBounds.Width : Width;

        WindowState = WindowState.Normal;
        Left = screen.X - (restoredWidth * horizontalRatio);
        Top = Math.Max(SystemParameters.WorkArea.Top, screen.Y - 24);
    }

    private void Window_StateChanged(object sender, EventArgs e) => ApplyWindowStateVisuals();

    private void ApplyWindowStateVisuals()
    {
        if (RootCard is null || MaximizeGlyph is null || MaximizeRestoreButton is null) return;
        bool maximized = WindowState == WindowState.Maximized;
        RootCard.Margin = maximized ? new Thickness(0) : new Thickness(10);
        RootCard.CornerRadius = maximized ? new CornerRadius(0) : new CornerRadius(18);
        MaximizeGlyph.Data = Geometry.Parse(maximized
            ? "M 3,1 L 10,1 L 10,8 L 8,8 M 1,3 L 8,3 L 8,10 L 1,10 Z"
            : "M 1,1 L 10,1 L 10,10 L 1,10 Z");
        string actionName = maximized ? "还原控制中心" : "最大化控制中心";
        AutomationProperties.SetName(MaximizeRestoreButton, actionName);
        ToolTipService.SetToolTip(MaximizeRestoreButton, maximized ? "还原" : "最大化");
    }

    private IntPtr WindowMessageHook(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != WmNcHitTest || WindowState == WindowState.Maximized) return IntPtr.Zero;
        if (!GetWindowRect(hwnd, out NativeRect bounds)) return IntPtr.Zero;

        int screenX = unchecked((short)(long)lParam);
        int screenY = unchecked((short)((long)lParam >> 16));
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        double borderPixels = 8 * Math.Max(dpi.DpiScaleX, dpi.DpiScaleY);
        int result = WindowResizeHitTest.Resolve(
            screenX - bounds.Left,
            screenY - bounds.Top,
            bounds.Right - bounds.Left,
            bounds.Bottom - bounds.Top,
            borderPixels);
        if (result == WindowResizeHitTest.Client) return IntPtr.Zero;

        handled = true;
        return new IntPtr(result);
    }

    private async void SaveDaily_Click(object sender, RoutedEventArgs e)
    {
        try { await viewModel.SaveDailyPlanAsync(); DailyStatus.Text = "每日目标已保存，下次生成每日计划时生效。"; }
        catch (Exception ex) { DailyStatus.Text = $"保存失败：{ex.Message}"; }
    }

    private async void RefreshProgress_Click(object sender, RoutedEventArgs e)
    {
        try { await viewModel.RefreshProgressAsync(); DailyStatus.Text = "今日进度已刷新。"; }
        catch (Exception ex) { DailyStatus.Text = $"读取失败：{ex.Message}"; }
    }

    private async void VocabularySearch_Click(object sender, RoutedEventArgs e)
    {
        try { await viewModel.SearchVocabularyAsync(); }
        catch (Exception ex) { ShowPageError(ex); }
    }

    private async void ConfusableSearch_Click(object sender, RoutedEventArgs e)
    {
        try { await viewModel.SearchConfusablesAsync(); }
        catch (Exception ex) { ShowPageError(ex); }
    }

    private async void VocabularySearch_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && viewModel.IsVocabularySuggestionOpen)
        {
            viewModel.DismissSuggestions(confusable: false);
            e.Handled = true;
            return;
        }
        if (viewModel.IsVocabularySuggestionOpen && MoveSuggestionSelection(VocabularySuggestionList, e.Key))
        {
            e.Handled = true;
            return;
        }
        if (e.Key != Key.Enter) return;

        e.Handled = true;
        try
        {
            if (viewModel.IsVocabularySuggestionOpen && VocabularySuggestionList.SelectedItem is WordSuggestion picked)
            {
                await viewModel.CommitVocabularySuggestionAsync(picked);
                VocabularySearchBox.Focus();
                return;
            }
            await viewModel.SearchVocabularyAsync();
        }
        catch (Exception ex) { ShowPageError(ex); }
    }

    private async void ConfusableSearch_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && viewModel.IsConfusableSuggestionOpen)
        {
            viewModel.DismissSuggestions(confusable: true);
            e.Handled = true;
            return;
        }
        if (viewModel.IsConfusableSuggestionOpen && MoveSuggestionSelection(ConfusableSuggestionList, e.Key))
        {
            e.Handled = true;
            return;
        }
        if (e.Key != Key.Enter) return;

        e.Handled = true;
        try
        {
            if (viewModel.IsConfusableSuggestionOpen && ConfusableSuggestionList.SelectedItem is WordSuggestion picked)
            {
                await viewModel.CommitConfusableSuggestionAsync(picked);
                ConfusableSearchBox.Focus();
                return;
            }
            await viewModel.SearchConfusablesAsync();
        }
        catch (Exception ex) { ShowPageError(ex); }
    }

    private async void VocabularySuggestionList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ListBox list) return;
        if (list.ContainerFromElement(e.OriginalSource as DependencyObject) is not ListBoxItem { DataContext: WordSuggestion picked }) return;
        e.Handled = true;
        try { await viewModel.CommitVocabularySuggestionAsync(picked); }
        catch (Exception ex) { ShowPageError(ex); }
        VocabularySearchBox.Focus();
    }

    private async void ConfusableSuggestionList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ListBox list) return;
        if (list.ContainerFromElement(e.OriginalSource as DependencyObject) is not ListBoxItem { DataContext: WordSuggestion picked }) return;
        e.Handled = true;
        try { await viewModel.CommitConfusableSuggestionAsync(picked); }
        catch (Exception ex) { ShowPageError(ex); }
        ConfusableSearchBox.Focus();
    }

    private static bool MoveSuggestionSelection(ListBox list, Key key)
    {
        if (key is not (Key.Down or Key.Up) || list.Items.Count == 0) return false;
        int index = key == Key.Down
            ? Math.Min(list.SelectedIndex + 1, list.Items.Count - 1)
            : Math.Max(list.SelectedIndex - 1, 0);
        list.SelectedIndex = index;
        list.ScrollIntoView(list.Items[index]);
        return true;
    }

    private async void LoadSlashed_Click(object sender, RoutedEventArgs e)
    {
        try { await viewModel.LoadSlashedPageAsync(); }
        catch (Exception ex) { ShowPageError(ex); }
    }

    private async void SlashedPrevious_Click(object sender, RoutedEventArgs e)
    {
        try { await viewModel.ChangeSlashedPageAsync(-1); }
        catch (Exception ex) { ShowPageError(ex); }
    }

    private async void SlashedNext_Click(object sender, RoutedEventArgs e)
    {
        try { await viewModel.ChangeSlashedPageAsync(1); }
        catch (Exception ex) { ShowPageError(ex); }
    }

    private async void RestoreSlashed_Click(object sender, RoutedEventArgs e)
    {
        try { await viewModel.RestoreSelectedSlashedAsync(); }
        catch (Exception ex) { ShowPageError(ex); }
    }

    private async void SavePronunciation_Click(object sender, RoutedEventArgs e)
    {
        try { await viewModel.Pronunciation.SaveAsync(); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "发音设置保存失败", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void Shortcut_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox box || box.Tag is not ShortcutBindingItemViewModel item) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
        item.Record(WpfShortcutChordCapture.FromKey(key, Keyboard.Modifiers));
        e.Handled = true;
    }

    private void RestoreShortcut_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is ShortcutBindingItemViewModel item) item.RestoreDefault();
    }

    private static string PictureFilter()
    {
        const string common = "*.png;*.jpg;*.jpeg;*.jfif;*.webp;*.bmp;*.gif;*.tif;*.tiff;*.heic;*.heif;*.avif;*.ico;*.wdp;*.jxr;*.dng";
        IEnumerable<string> extensions = common.Split(';');
        try
        {
            var installed = Windows.Graphics.Imaging.BitmapDecoder.GetDecoderInformationEnumerator()
                .SelectMany(codec => codec.FileExtensions)
                .Where(ext => ext.StartsWith('.') && ext.Skip(1).All(char.IsAsciiLetterOrDigit))
                .Select(ext => "*" + ext).ToArray();
            extensions = extensions.Concat(installed);
        }
        catch (Exception) { /* The picker still accepts every file via the second filter. */ }
        return $"图片文件|{string.Join(";", extensions.Distinct(StringComparer.OrdinalIgnoreCase))}|所有文件|*.*";
    }

    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Filter = PictureFilter(),
            Title = "选择图片背景"
        };
        if (dialog.ShowDialog(this) == true) await ImportPictureAsync(dialog.FileName);
    }

    private static string? DroppedFile(DragEventArgs e) =>
        e.Data.GetData(DataFormats.FileDrop) is string[] { Length: 1 } files ? files[0] : null;

    private void Picture_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = DroppedFile(e) is null ? DragDropEffects.None : DragDropEffects.Copy;
        e.Handled = true;
    }

    private async void Picture_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (DroppedFile(e) is { } path) await ImportPictureAsync(path);
    }

    private async Task ImportPictureAsync(string path)
    {
        if (!PictureSettings.IsEnabled) return;
        PictureSettings.IsEnabled = false;
        ThemeStatus.Text = "正在适配图片…";
        try
        {
            await viewModel.Theme.ImportAsync(path, viewModel.Theme.Opacity);
            ThemeStatus.Text = viewModel.Theme.Opacity == 0
                ? "图片已保存。调高背景浓度即可显示。" : "背景已更新，调整浓度可实时预览。";
        }
        catch (Exception ex) { ThemeStatus.Text = $"未更换背景。{ex.Message}"; }
        finally { PictureSettings.IsEnabled = true; }
    }

    private async void Reset_Click(object sender, RoutedEventArgs e)
    {
        try { await viewModel.Theme.ResetAsync(); ThemeStatus.Text = "已恢复默认背景"; }
        catch (Exception ex) { ThemeStatus.Text = $"恢复失败：{ex.Message}"; }
    }

    private void ThemeFeedback(string message) => Dispatcher.InvokeAsync(() => ThemeStatus.Text = message);

    private void ViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ControlCenterViewModel.IsLoading) && !viewModel.IsLoading)
            RefreshDifficultIfVisible();
        if (e.PropertyName == nameof(ControlCenterViewModel.AlwaysOnTopEnabled))
            AlwaysOnTopChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!PermitClose)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        viewModel.Theme.Feedback -= ThemeFeedback;
        viewModel.PropertyChanged -= ViewModelPropertyChanged;
        if (windowSource is not null)
        {
            windowSource.RemoveHook(WindowMessageHook);
            windowSource = null;
        }
        base.OnClosing(e);
    }

    private void ShowPageError(Exception exception) =>
        MessageBox.Show(this, exception.Message, "控制中心操作失败", MessageBoxButton.OK, MessageBoxImage.Warning);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }
}

internal static class WindowResizeHitTest
{
    internal const int Client = 1;
    private const int Left = 10;
    private const int Right = 11;
    private const int Top = 12;
    private const int TopLeft = 13;
    private const int TopRight = 14;
    private const int Bottom = 15;
    private const int BottomLeft = 16;
    private const int BottomRight = 17;

    internal static int Resolve(double x, double y, double width, double height, double borderThickness)
    {
        bool left = x >= 0 && x < borderThickness;
        bool right = x <= width && x > width - borderThickness;
        bool top = y >= 0 && y < borderThickness;
        bool bottom = y <= height && y > height - borderThickness;

        if (top && left) return TopLeft;
        if (top && right) return TopRight;
        if (bottom && left) return BottomLeft;
        if (bottom && right) return BottomRight;
        if (left) return Left;
        if (right) return Right;
        if (top) return Top;
        if (bottom) return Bottom;
        return Client;
    }
}
