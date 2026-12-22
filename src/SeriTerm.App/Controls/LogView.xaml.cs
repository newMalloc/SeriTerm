using System.ComponentModel;
using System.Collections.Specialized;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using SeriTerm.App.ViewModels;
using SeriTerm.Core.Documents;
using SeriTerm.Core.Pipeline;
using Windows.UI.Core;
using VirtualKey = Windows.System.VirtualKey;

namespace SeriTerm.App.Controls;

public sealed partial class LogView : UserControl
{
    private MainViewModel? _viewModel;

    public LogView()
    {
        InitializeComponent();
        LogText.FollowPaused += (_, _) => _viewModel?.PauseAutoScroll();
        LogText.FollowResumed += (_, _) => _viewModel?.ResumeAutoScroll();
        DataContextChanged += (_, e) => Attach(e.NewValue as MainViewModel);
        Loaded += (_, _) => Attach(DataContext as MainViewModel);
        Unloaded += (_, _) => Attach(null, updateView: false);
    }

    public bool IsLogTextFocused => ContainsFocus(LogText);

    internal void CopySelection() => LogText.CopySelection();

    public void FocusSearch()
    {
        if (_viewModel?.SearchVisible == true)
            QueueSearchFocus();
        else
            _viewModel?.OpenSearchCommand.Execute(null);
    }

    public void CloseSearch()
    {
        var restoreFocus = ContainsFocus(SearchOverlay);
        _viewModel?.CloseSearchCommand.Execute(null);
        if (restoreFocus)
            LogText.Focus(FocusState.Programmatic);
    }

    private bool ContainsFocus(DependencyObject element)
    {
        if (XamlRoot is null)
            return false;

        var focused = FocusManager.GetFocusedElement(XamlRoot) as DependencyObject;
        for (var current = focused; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(element, current))
                return true;
        }
        return false;
    }

    private void Attach(MainViewModel? viewModel, bool updateView = true)
    {
        if (ReferenceEquals(_viewModel, viewModel))
            return;

        if (_viewModel is { } previous)
        {
            previous.Log.ContentChanged -= OnContentChanged;
            previous.Log.SearchChanged -= OnSearchChanged;
            previous.LogMarks.CollectionChanged -= OnMarksChanged;
            previous.PropertyChanged -= OnViewModelPropertyChanged;
            previous.ScrollToLineRequested -= OnScrollToLineRequested;
            previous.ScrollToEndRequested -= OnScrollToEndRequested;
        }

        _viewModel = viewModel;
        if (viewModel is not null)
        {
            viewModel.Log.ContentChanged += OnContentChanged;
            viewModel.Log.SearchChanged += OnSearchChanged;
            viewModel.LogMarks.CollectionChanged += OnMarksChanged;
            viewModel.PropertyChanged += OnViewModelPropertyChanged;
            viewModel.ScrollToLineRequested += OnScrollToLineRequested;
            viewModel.ScrollToEndRequested += OnScrollToEndRequested;
        }

        if (!updateView)
            return;

        LogText.SetDocument(viewModel?.Log);
        UpdateMarks();
        UpdatePresentation();
        OnSearchChanged(this, EventArgs.Empty);
        UpdateOverlays();
    }

    private void OnContentChanged(object? sender, LogContentChange change) => LogText.UpdateDocument(change);

    private void OnMarksChanged(object? sender, NotifyCollectionChangedEventArgs e) => UpdateMarks();

    private void UpdateMarks() => LogText.SetMarks(_viewModel?.LogMarks.Select(item => item.TargetSequence) ?? []);

    private void OnSearchChanged(object? sender, EventArgs e)
    {
        var query = _viewModel?.SearchText ?? string.Empty;
        var caseSensitive = _viewModel?.SearchCaseSensitive == true;
        var log = _viewModel?.Log;
        var index = log?.CurrentMatchIndex ?? -1;
        var currentMatch = log is not null && index >= 0 && index < log.Matches.Count ? log.Matches[index] : null;
        LogText.SetSearch(query, caseSensitive, currentMatch);
    }

    private void UpdatePresentation()
    {
        if (_viewModel is not { } model)
            return;

        LogText.SetPresentation(model.LogFontFamily, model.LogFontSize, model.ShowTimestamp,
            model.ShowLogLineNumbers, model.LineWrap);
        LogText.SetFollowing(model.AutoScroll);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.ShowTimestamp):
            case nameof(MainViewModel.ShowLogLineNumbers):
            case nameof(MainViewModel.LineWrap):
            case nameof(MainViewModel.LogFontFamily):
            case nameof(MainViewModel.LogFontSize):
            case nameof(MainViewModel.AutoScroll):
                UpdatePresentation();
                break;
            case nameof(MainViewModel.SearchVisible):
                UpdateOverlays();
                if (_viewModel?.SearchVisible == true)
                    QueueSearchFocus();
                break;
            case nameof(MainViewModel.IsPaused):
            case nameof(MainViewModel.HasPendingNewLines):
            case nameof(MainViewModel.HasSearchFavorites):
                UpdateOverlays();
                break;
        }
    }

    private void UpdateOverlays()
    {
        SearchOverlay.Visibility = _viewModel?.SearchVisible == true ? Visibility.Visible : Visibility.Collapsed;
        SearchFavorites.Visibility = _viewModel?.HasSearchFavorites == true ? Visibility.Visible : Visibility.Collapsed;
        NewDataBar.Visibility = _viewModel?.HasPendingNewLines == true ? Visibility.Visible : Visibility.Collapsed;
        PausedBar.Visibility = _viewModel?.IsPaused == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void QueueSearchFocus() => DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
    {
        if (_viewModel?.SearchVisible != true || SearchOverlay.Visibility != Visibility.Visible)
            return;

        SearchBox.Focus(FocusState.Programmatic);
        SearchBox.SelectAll();
    });

    private void OnSearchBoxKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_viewModel is null)
            return;

        switch (e.Key)
        {
            case VirtualKey.Enter when IsKeyDown(VirtualKey.Shift):
                _viewModel.SearchPreviousCommand.Execute(null);
                break;
            case VirtualKey.Enter:
                _viewModel.SearchNextCommand.Execute(null);
                break;
            case VirtualKey.Escape:
                CloseSearch();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    internal static bool IsKeyDown(VirtualKey key) =>
        (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) != 0;

    private void OnCloseSearchClick(object sender, RoutedEventArgs e) => CloseSearch();

    private void OnCopyLogClick(object sender, RoutedEventArgs e) => CopySelection();

    private void OnSelectAllLogClick(object sender, RoutedEventArgs e) => LogText.SelectAll();

    private void OnApplyFavoriteClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string word })
            _viewModel?.ApplySearchFavoriteCommand.Execute(word);
        QueueSearchFocus();
    }

    private void OnRemoveFavoriteClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string word })
            _viewModel?.RemoveSearchFavoriteCommand.Execute(word);
    }

    private void OnScrollToLineRequested(object? sender, DisplayLine? record)
    {
        if (record is null || _viewModel is not { } model)
            return;

        var index = model.Log.Lines.IndexOf(record);
        if (index >= 0)
            LogText.ScrollToMatch(index);
    }

    private void OnScrollToEndRequested(object? sender, EventArgs e) => LogText.ScrollToLatest();
}
