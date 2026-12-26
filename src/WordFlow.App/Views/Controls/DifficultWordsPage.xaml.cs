using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WordFlow.App.ViewModels;
using WordFlow.Application.Shortcuts;
using WordFlow.Domain.Scheduling;

namespace WordFlow.App.Views.Controls;

public partial class DifficultWordsPage : UserControl
{
    private DifficultWordsViewModel? Model => DataContext as DifficultWordsViewModel;

    public DifficultWordsPage()
    {
        InitializeComponent();
        Answer.IsVisibleChanged += (_, _) =>
        {
            if (Answer.IsVisible) Motion.Enter(Answer);
        };
        IsVisibleChanged += async (_, _) =>
        {
            if (!IsVisible && Model is { Practicing: true } model) await model.FinishAsync();
        };
    }

    private void Start_Click(object sender, RoutedEventArgs e) => Model?.Start();
    private void Quick_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: int count }) Model?.Start(batchSize: count);
    }
    private void Single_Click(object sender, RoutedEventArgs e) => Model?.Start(selectedOnly: true);
    private void Retry_Click(object sender, RoutedEventArgs e) => Model?.Start(retry: true);
    private void Speak_Click(object sender, RoutedEventArgs e) => Model?.Pronounce();
    private void Reveal_Click(object sender, RoutedEventArgs e) => Model?.Reveal();
    private async void Finish_Click(object sender, RoutedEventArgs e) => await Model!.FinishAsync();
    private async void Compare_Click(object sender, RoutedEventArgs e) => await Model!.CompareAsync();
    private async void Refresh_Click(object sender, RoutedEventArgs e) => await Model!.RefreshAsync();
    private void Again_Click(object sender, RoutedEventArgs e) => Submit(Rating.Again);
    private void Hard_Click(object sender, RoutedEventArgs e) => Submit(Rating.Hard);
    private void Good_Click(object sender, RoutedEventArgs e) => Submit(Rating.Good);

    private async void Submit(Rating rating)
    {
        if (Model is not { Practicing: true } model) return;
        if (!model.Revealed) { model.Reveal(); return; }
        await model.RateAsync(rating);
        PromptScroll.ScrollToTop();
    }

    internal void HandleShortcut(ShortcutAction action)
    {
        Motion.Press(action switch
        {
            ShortcutAction.Again => AgainButton,
            ShortcutAction.Hard => HardButton,
            ShortcutAction.Good => GoodButton,
            ShortcutAction.ToggleConfusables => CompareButton,
            _ => null
        });
        switch (action)
        {
            case ShortcutAction.Again: Submit(Rating.Again); break;
            case ShortcutAction.Hard: Submit(Rating.Hard); break;
            case ShortcutAction.Good: Submit(Rating.Good); break;
            case ShortcutAction.Pronounce: Model?.Pronounce(); break;
            case ShortcutAction.ToggleConfusables: _ = Model!.CompareAsync(); break;
        }
    }

    internal void HandlePracticeKey(KeyEventArgs args)
    {
        if (Model is not { Practicing: true } model || Keyboard.Modifiers != ModifierKeys.None) return;
        if (args.Key == Key.Escape) { args.Handled = true; _ = model.FinishAsync(); }
        else if (args.Key == Key.Space) { args.Handled = true; model.Reveal(); }
    }
}
