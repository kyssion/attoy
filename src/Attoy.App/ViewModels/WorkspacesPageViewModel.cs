using System.Collections.ObjectModel;
using Attoy.App.Services;
using Attoy.Core.Hosts;
using Attoy.Core.Workspaces;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Attoy.App.ViewModels;

public sealed record WorkspaceLayoutOption(WorkspaceLayout Value, string Label);
public sealed record WorkspaceListItem(WorkspaceTemplate Template)
{
    public string Id => Template.Id;
    public string Name => Template.Name;
    public string Summary => Localization.FormatCurrent("i18n.page_vm.workspaces.summary_format", Template.Terminals.Count, Template.Columns, Template.Layout);
    public string TerminalsLine => string.Join(" · ", Template.Terminals.Select(t => t.IsLocal
        ? Localization.TCurrent("i18n.page_vm.workspaces.target_local")
        : (t.Title ?? t.HostId ?? Localization.TCurrent("i18n.page_vm.workspaces.target_host"))));
}

public sealed record WorkspaceTerminalItem(WorkspaceTerminal Terminal, int Index)
{
    public string Summary => (Terminal.IsLocal
            ? Localization.FormatCurrent("i18n.page_vm.workspaces.terminal_summary_local_format", Index + 1)
            : Localization.FormatCurrent("i18n.page_vm.workspaces.terminal_summary_host_format", Index + 1, Terminal.HostId)) +
        (string.IsNullOrWhiteSpace(Terminal.Title) ? string.Empty : " · " + Terminal.Title) +
        (string.IsNullOrWhiteSpace(Terminal.Command) ? string.Empty : " · " + Terminal.Command);
    public string Target => Terminal.IsLocal
        ? Localization.TCurrent("i18n.page_vm.workspaces.target_local")
        : Localization.TCurrent("i18n.page_vm.workspaces.target_host");
}

public sealed partial class WorkspacesPageViewModel : PageViewModel
{
    private readonly WorkspaceCatalog _catalog;
    private readonly HostCatalog? _hosts;
    private byte[]? _editingRevision;
    private bool _loading;

    public WorkspacesPageViewModel(WorkspaceCatalog catalog, HostCatalog? hosts = null)
    {
        _catalog = catalog;
        _hosts = hosts;
        LayoutOptions =
        [
            new WorkspaceLayoutOption(WorkspaceLayout.Grid, Localization.TCurrent("i18n.page_vm.workspaces.layout_grid")),
            new WorkspaceLayoutOption(WorkspaceLayout.SingleColumn, Localization.TCurrent("i18n.page_vm.workspaces.layout_single_column")),
            new WorkspaceLayoutOption(WorkspaceLayout.MainRight, Localization.TCurrent("i18n.page_vm.workspaces.layout_main_right")),
            new WorkspaceLayoutOption(WorkspaceLayout.MainBottom, Localization.TCurrent("i18n.page_vm.workspaces.layout_main_bottom")),
            new WorkspaceLayoutOption(WorkspaceLayout.Tabs, Localization.TCurrent("i18n.page_vm.workspaces.layout_tabs")),
        ];
        _selectedLayout = LayoutOptions[0];
        TargetOptions =
        [
            new HostOption("local", Localization.TCurrent("i18n.page_vm.workspaces.target_local_terminal")),
            new HostOption("host", Localization.TCurrent("i18n.page_vm.workspaces.target_ssh_host")),
        ];
        _selectedTarget = TargetOptions[0];
        Reload();
    }

    public override string Title => Localization.TCurrent("i18n.page_vm.workspaces.title");
    public override string Subtitle => Localization.TCurrent("i18n.page_vm.workspaces.subtitle");
    public IReadOnlyList<WorkspaceLayoutOption> LayoutOptions { get; }
    public IReadOnlyList<HostOption> TargetOptions { get; }
    public ObservableCollection<WorkspaceListItem> Templates { get; } = [];
    public ObservableCollection<HostOption> HostOptions { get; } = [];
    public ObservableCollection<WorkspaceTerminalItem> EditorTerminals { get; } = [];

    [ObservableProperty] private WorkspaceListItem? _selectedTemplate;
    [ObservableProperty] private bool _isEditorOpen;
    [ObservableProperty] private bool _isNewTemplate;
    [ObservableProperty] private string _editorTitle = Localization.TCurrent("i18n.page_vm.workspaces.editor_title_new");
    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private WorkspaceLayoutOption _selectedLayout;
    [ObservableProperty] private string _columnsText = "2";
    [ObservableProperty] private HostOption _selectedTarget;
    [ObservableProperty] private HostOption? _selectedHost;
    [ObservableProperty] private string _localShell = string.Empty;
    [ObservableProperty] private string _terminalTitle = string.Empty;
    [ObservableProperty] private string _terminalCommand = string.Empty;
    [ObservableProperty] private WorkspaceTerminalItem? _selectedEditorTerminal;
    [ObservableProperty] private string _errorMessage = string.Empty;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private string _draftTitle = Localization.TCurrent("i18n.page_vm.workspaces.draft_title_default");
    [ObservableProperty] private bool _isDraftOptionsExpanded = true;
    public string DraftToggleLabel => IsDraftOptionsExpanded ? Localization.TCurrent("workspaces.draft_collapse") : Localization.TCurrent("workspaces.draft_expand");
    partial void OnIsDraftOptionsExpandedChanged(bool value) => OnPropertyChanged(nameof(DraftToggleLabel));
    [RelayCommand]
    private void ToggleDraftOptions() => IsDraftOptionsExpanded = !IsDraftOptionsExpanded;
    [ObservableProperty] private bool _isDeleteConfirming;
    [ObservableProperty] private string _deleteConfirmText = string.Empty;

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusMessage);
    public bool HasTemplates => Templates.Count > 0;
    public bool IsHostTarget => SelectedTarget.Value == "host";
    public bool IsLocalTarget => !IsHostTarget;
    public string EmptyText => Localization.TCurrent("i18n.page_vm.workspaces.empty_text");
    public event Action<WorkspaceTemplate>? OpenRequested;
    public event Action<WorkspaceTemplate>? OpenDraftRequested;
    public event Action? CaptureCurrentRequested;

    partial void OnErrorMessageChanged(string value) => OnPropertyChanged(nameof(HasError));
    partial void OnStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasStatus));
    partial void OnSelectedLayoutChanged(WorkspaceLayoutOption value) { }
    partial void OnSelectedTargetChanged(HostOption value)
    {
        OnPropertyChanged(nameof(IsHostTarget));
        OnPropertyChanged(nameof(IsLocalTarget));
    }
    partial void OnSelectedTemplateChanged(WorkspaceListItem? value)
    {
        if (_loading || value is null) return;
        LoadEditor(value.Template);
    }

    /// <summary>Reloads templates after an external change (backup import / sync).</summary>
    public void RefreshFromStore() => Reload();

    private void Reload()
    {
        _loading = true;
        Templates.Clear();
        foreach (var template in _catalog.List()) Templates.Add(new WorkspaceListItem(template));
        HostOptions.Clear();
        if (_hosts is not null)
        {
            try
            {
                foreach (var host in _hosts.List().Where(h => h.Protocol == HostProtocol.Ssh).OrderBy(h => h.Label, StringComparer.OrdinalIgnoreCase))
                    HostOptions.Add(new HostOption(host.Id, $"{host.Label} ({host.Address}:{host.Port})"));
            }
            catch (Exception) { }
        }
        _loading = false;
        OnPropertyChanged(nameof(HasTemplates));
        OnPropertyChanged(nameof(EmptyText));
    }

    private void LoadEditor(WorkspaceTemplate template)
    {
        _loading = true;
        _editingRevision = _catalog.GetRevision(template.Id);
        IsEditorOpen = true;
        IsNewTemplate = false;
        EditorTitle = Localization.FormatCurrent("i18n.page_vm.workspaces.editor_title_edit_format", template.Name);
        ErrorMessage = string.Empty;
        IsDeleteConfirming = false;
        Name = template.Name;
        SelectedLayout = LayoutOptions.FirstOrDefault(o => o.Value == template.Layout) ?? LayoutOptions[0];
        ColumnsText = template.Columns.ToString();
        EditorTerminals.Clear();
        var index = 0;
        foreach (var terminal in template.Terminals) EditorTerminals.Add(new WorkspaceTerminalItem(terminal, index++));
        SelectedEditorTerminal = null;
        _loading = false;
    }

    [RelayCommand]
    private void BeginNew()
    {
        _editingRevision = null;
        _loading = true;
        SelectedTemplate = null;
        IsEditorOpen = true;
        IsNewTemplate = true;
        EditorTitle = Localization.TCurrent("i18n.page_vm.workspaces.editor_title_new");
        ErrorMessage = string.Empty;
        IsDeleteConfirming = false;
        Name = string.Empty;
        SelectedLayout = LayoutOptions[0];
        ColumnsText = "2";
        EditorTerminals.Clear();
        SelectedEditorTerminal = null;
        _loading = false;
    }

    [RelayCommand]
    private void CancelEdit()
    {
        IsEditorOpen = false;
        IsDeleteConfirming = false;
        ErrorMessage = string.Empty;
        SelectedTemplate = null;
    }

    [RelayCommand]
    private void AddTerminal()
    {
        ErrorMessage = string.Empty;
        if (EditorTerminals.Count >= WorkspaceTemplate.MaxTerminals)
        {
            ErrorMessage = Localization.FormatCurrent("i18n.page_vm.workspaces.error_max_terminals_format", WorkspaceTemplate.MaxTerminals);
            return;
        }
        if (IsHostTarget && string.IsNullOrWhiteSpace(SelectedHost?.Value))
        {
            ErrorMessage = Localization.TCurrent("i18n.page_vm.workspaces.error_select_host");
            return;
        }
        if (TerminalCommand.Contains('\n') || TerminalCommand.Contains('\r'))
        {
            ErrorMessage = Localization.TCurrent("i18n.page_vm.workspaces.error_command_single_line");
            return;
        }
        var terminal = new WorkspaceTerminal
        {
            HostId = IsHostTarget ? SelectedHost?.Value : null,
            LocalShell = IsHostTarget ? null : (string.IsNullOrWhiteSpace(LocalShell) ? null : LocalShell.Trim()),
            Title = string.IsNullOrWhiteSpace(TerminalTitle) ? null : TerminalTitle.Trim(),
            Command = string.IsNullOrWhiteSpace(TerminalCommand) ? null : TerminalCommand.Trim(),
        };
        EditorTerminals.Add(new WorkspaceTerminalItem(terminal, EditorTerminals.Count));
        TerminalTitle = string.Empty;
        TerminalCommand = string.Empty;
        SelectedEditorTerminal = null;
        ErrorMessage = string.Empty;
    }

    [RelayCommand]
    private void RemoveTerminal()
    {
        if (SelectedEditorTerminal is null) { ErrorMessage = Localization.TCurrent("i18n.page_vm.workspaces.error_select_terminal_to_remove"); return; }
        EditorTerminals.Remove(SelectedEditorTerminal);
        RenumberTerminals();
        SelectedEditorTerminal = null;
    }

    private void RenumberTerminals()
    {
        var items = EditorTerminals.Select(t => t.Terminal).ToList();
        EditorTerminals.Clear();
        for (var i = 0; i < items.Count; i++) EditorTerminals.Add(new WorkspaceTerminalItem(items[i], i));
    }

    private bool TryBuildEditorTemplate(bool requireName, out WorkspaceTemplate template, out string error)
    {
        template = new WorkspaceTemplate();
        error = string.Empty;
        if (!int.TryParse(ColumnsText.Trim(), out var columns) || columns is < 1 or > 4)
        {
            error = Localization.TCurrent("i18n.page_vm.workspaces.error_columns_invalid");
            return false;
        }
        if (EditorTerminals.Count == 0)
        {
            error = Localization.TCurrent("i18n.page_vm.workspaces.error_need_terminal");
            return false;
        }
        var name = Name.Trim();
        if (requireName && string.IsNullOrWhiteSpace(name))
        {
            error = Localization.TCurrent("i18n.page_vm.workspaces.error_name_required");
            return false;
        }
        if (string.IsNullOrWhiteSpace(name)) name = Localization.TCurrent("i18n.page_vm.workspaces.draft_title_default");
        var built = new WorkspaceTemplate
        {
            Id = IsNewTemplate ? string.Empty : SelectedTemplate?.Template.Id ?? string.Empty,
            Name = name,
            Layout = SelectedLayout.Value,
            Columns = columns,
            Terminals = EditorTerminals.Select(t => t.Terminal).ToList(),
        };
        IReadOnlyDictionary<string, string>? known = null;
        if (_hosts is not null)
            known = _hosts.List().ToDictionary(h => h.Id, h => h.Label, StringComparer.Ordinal);
        var errors = WorkspaceValidator.Validate(built, known);
        if (errors.Count > 0)
        {
            error = string.Join(Localization.TCurrent("i18n.page_vm.common.list_separator"), errors);
            return false;
        }
        template = built;
        return true;
    }

    [RelayCommand]
    private void OpenDraft()
    {
        ErrorMessage = string.Empty;
        if (!TryBuildEditorTemplate(requireName: false, out var template, out var error))
        {
            ErrorMessage = error;
            return;
        }
        var draftName = string.IsNullOrWhiteSpace(Name) ? (string.IsNullOrWhiteSpace(DraftTitle) ? Localization.TCurrent("i18n.page_vm.workspaces.draft_title_default") : DraftTitle.Trim()) : template.Name;
        template = template with
        {
            Id = string.Empty, SortOrder = 0,
            Name = draftName,
        };
        DraftTitle = draftName;
        OpenDraftRequested?.Invoke(template);
        StatusMessage = Localization.FormatCurrent("i18n.page_vm.workspaces.status_draft_opened_format", template.Name);
    }

    [RelayCommand]
    private void Save()
    {
        ErrorMessage = string.Empty;
        if (!TryBuildEditorTemplate(requireName: true, out var template, out var error))
        {
            ErrorMessage = error;
            return;
        }
        IReadOnlyDictionary<string, string>? known = null;
        if (_hosts is not null)
            known = _hosts.List().ToDictionary(h => h.Id, h => h.Label, StringComparer.Ordinal);
        try
        {
            if (IsNewTemplate) _catalog.Add(template, known);
            else
            {
                if (SelectedTemplate is null) { ErrorMessage = Localization.TCurrent("i18n.page_vm.workspaces.error_select_template_to_save"); return; }
                _catalog.Update(template, _editingRevision ?? throw new WorkspaceValidationException([Localization.TCurrent("i18n.page_vm.common.missing_edit_revision")]), known);
            }
            Reload();
            IsEditorOpen = false;
            IsDeleteConfirming = false;
            StatusMessage = IsNewTemplate
                ? Localization.TCurrent("i18n.page_vm.workspaces.status_template_created")
                : Localization.TCurrent("i18n.page_vm.workspaces.status_template_saved");
            SelectedTemplate = null;
        }
        catch (WorkspaceValidationException ex)
        {
            ErrorMessage = string.Join(Localization.TCurrent("i18n.page_vm.common.list_separator"), ex.Errors);
        }
        catch (Attoy.Core.Records.ConfigConflictException)
        {
            ErrorMessage = Localization.TCurrent("i18n.page_vm.workspaces.error_template_conflict");
            Reload();
        }
        catch (Attoy.Core.Records.ConfigStoreException ex)
        {
            ErrorMessage = ex.Message;
            Reload();
        }
    }

    [RelayCommand]
    private void RequestDelete()
    {
        if (SelectedTemplate is null) return;
        DeleteConfirmText = Localization.FormatCurrent("i18n.page_vm.workspaces.delete_confirm_format", SelectedTemplate.Name);
        IsDeleteConfirming = true;
    }

    [RelayCommand]
    private void CancelDelete() => IsDeleteConfirming = false;

    [RelayCommand]
    private void ConfirmDelete()
    {
        if (SelectedTemplate is null) return;
        try
        {
            _catalog.Delete(SelectedTemplate.Id);
            IsDeleteConfirming = false;
            IsEditorOpen = false;
            SelectedTemplate = null;
            Reload();
            StatusMessage = Localization.TCurrent("i18n.page_vm.workspaces.status_template_deleted");
        }
        catch (Exception ex) when (ex is Attoy.Core.Records.ConfigStoreException or Attoy.Core.Records.ConfigConflictException)
        {
            ErrorMessage = ex.Message;
            IsDeleteConfirming = false;
            Reload();
        }
    }

    [RelayCommand]
    private void CaptureCurrent() => CaptureCurrentRequested?.Invoke();

    public bool MoveTemplate(WorkspaceListItem dragged, WorkspaceListItem target)
    {
        if (ReferenceEquals(dragged, target)) return false;
        var items = Templates.ToList();
        var from = items.IndexOf(dragged);
        var to = items.IndexOf(target);
        if (from < 0 || to < 0) return false;
        var movingDown = from < to;
        items.RemoveAt(from);
        var targetIndex = items.IndexOf(target);
        items.Insert(movingDown ? targetIndex + 1 : targetIndex, dragged);
        try
        {
            _catalog.Reorder(items.Select(item => item.Id).ToList());
            Reload();
            _loading = true;
            SelectedTemplate = Templates.FirstOrDefault(item => item.Id == dragged.Id);
            _loading = false;
            StatusMessage = Localization.FormatCurrent("i18n.page_vm.workspaces.status_template_reordered_format", dragged.Name);
            return true;
        }
        catch (Attoy.Core.Records.ConfigStoreException ex)
        {
            ErrorMessage = ex.Message;
            Reload();
            return false;
        }
        catch (Attoy.Core.Records.ConfigConflictException ex)
        {
            ErrorMessage = ex.Message;
            Reload();
            return false;
        }
    }

    [RelayCommand]
    private void MoveSelectedUp()
    {
        if (SelectedTemplate is null) return;
        var index = Templates.IndexOf(SelectedTemplate);
        if (index <= 0) return;
        MoveTemplate(SelectedTemplate, Templates[index - 1]);
    }

    [RelayCommand]
    private void MoveSelectedDown()
    {
        if (SelectedTemplate is null) return;
        var index = Templates.IndexOf(SelectedTemplate);
        if (index < 0 || index >= Templates.Count - 1) return;
        MoveTemplate(SelectedTemplate, Templates[index + 1]);
    }

    [RelayCommand]
    private void OpenSelected()
    {
        if (SelectedTemplate is null)
        {
            ErrorMessage = Localization.TCurrent("i18n.page_vm.workspaces.error_select_template");
            return;
        }
        OpenRequested?.Invoke(SelectedTemplate.Template);
    }

    [RelayCommand]
    private void Refresh() => Reload();
}
