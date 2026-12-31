using System.ComponentModel;
using Avalonia.Controls;
using Attoy.App.Services;
using Attoy.App.ViewModels;

namespace Attoy.App.Views;

/// <summary>Independent notes window sharing the notes view-model and guarding unsaved edits on close.</summary>
public sealed class NotesWindow : Window
{
    private readonly NotesPanelViewModel _viewModel;
    private bool _allowClose;

    public NotesWindow(NotesPanelViewModel viewModel)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        Title = viewModel.Title;
        Width = 1040;
        Height = 740;
        MinWidth = 640;
        MinHeight = 420;
        Content = new NotesPanelView { DataContext = viewModel };
        Closing += OnClosing;
        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        Closed += (_, _) => viewModel.PropertyChanged -= OnViewModelPropertyChanged;
    }

    public NotesPanelViewModel ViewModel => _viewModel;

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(NotesPanelViewModel.IsDirty))
            Title = _viewModel.Title + (_viewModel.IsDirty ? " *" : string.Empty);
    }

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_allowClose || !_viewModel.IsDirty) return;
        e.Cancel = true;
        var confirm = new ConfirmDialog(
            Localization.TCurrent("notes.close_title"),
            Localization.TCurrent("notes.close_message"),
            Localization.TCurrent("notes.close_discard"),
            Localization.TCurrent("notes.close_cancel"));
        if (await confirm.ShowDialog<bool>(this))
        {
            _allowClose = true;
            _viewModel.DiscardChanges();
            Close();
        }
    }

    public void CloseForShutdown()
    {
        _allowClose = true;
        Close();
    }
}
