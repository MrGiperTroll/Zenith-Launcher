using System;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using ZenithLauncher.Models;

namespace ZenithLauncher.ViewModels;

public sealed partial class ProviderOption(string id, string name, Action<ProviderOption> select) : ObservableObject
{
    public string Id { get; } = id;
    public string Name { get; } = name;
    [ObservableProperty] private bool _isSelected;
    internal void RefreshSelection() => OnPropertyChanged(nameof(IsSelected));
    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void Choose() => select(this);
}

public sealed partial class SourceFilterViewModel : ObservableObject
{
    private readonly Action<ContentSource> _onSourceChanged;
    public ObservableCollection<ProviderOption> Providers { get; } = new();
    public string? ProviderId { get; private set; }
    private bool _updating;

    internal void SetProviders((string Id, string Name)[] sources)
    {
        Providers.Clear();
        foreach (var source in sources) Providers.Add(new(source.Id, source.Name, Choose));
        if (ProviderId != null && !Providers.Any(p => p.Id == ProviderId)) SetSource(ContentSource.Modrinth);
        NotifyStateChanged();
    }

    private void Choose(ProviderOption option)
    {
        if (option.Id == ProviderId)
        {
            option.RefreshSelection();
            return;
        }
        ProviderId = option.Id;
        SetSource(ContentSource.Plugin);
        _onSourceChanged(ContentSource.Plugin);
    }

    [ObservableProperty]
    private ContentSource _selectedSource = ContentSource.Modrinth;

    [ObservableProperty]
    private bool _isModrinthSelected = true;

    [ObservableProperty]
    private bool _isCurseForgeSelected = false;

    public bool IsAllSource => IsModrinthSelected && IsCurseForgeSelected;
    public bool IsModrinthOnly => IsModrinthSelected && !IsCurseForgeSelected;
    public bool IsCurseForgeOnly => !IsModrinthSelected && IsCurseForgeSelected;

    public string ButtonText => SelectedSource == ContentSource.Plugin ? Providers.FirstOrDefault(p => p.Id == ProviderId)?.Name ?? "" :
        (IsModrinthSelected, IsCurseForgeSelected) switch
    {
        (true, true) => Providers.Count > 0 ? Services.L10n.T("source_all") : "Modrinth, CurseForge",
        (false, true) => "CurseForge",
        _ => "Modrinth"
    };

    public SourceFilterViewModel(ContentSource initial, Action<ContentSource> onSourceChanged)
    {
        _onSourceChanged = onSourceChanged;
        _selectedSource = initial;
        _isModrinthSelected = initial is ContentSource.Modrinth or ContentSource.All;
        _isCurseForgeSelected = initial is ContentSource.CurseForge or ContentSource.All;
    }

    partial void OnIsModrinthSelectedChanged(bool value)
    {
        if (_updating) return;
        if (!value && !IsCurseForgeSelected)
        {
            // Do not allow deselecting both: at least one source must remain active
            IsModrinthSelected = true;
            return;
        }

        SyncSource();
    }

    partial void OnIsCurseForgeSelectedChanged(bool value)
    {
        if (_updating) return;
        if (!value && !IsModrinthSelected)
        {
            // Do not allow deselecting both: at least one source must remain active
            IsCurseForgeSelected = true;
            return;
        }

        SyncSource();
    }

    private void SyncSource()
    {
        ProviderId = null;
        var newSource = (IsModrinthSelected, IsCurseForgeSelected) switch
        {
            (true, true) => ContentSource.All,
            (false, true) => ContentSource.CurseForge,
            _ => ContentSource.Modrinth
        };

        if (SelectedSource != newSource)
        {
            SelectedSource = newSource;
            NotifyStateChanged();
            _onSourceChanged(newSource);
        }
        else
        {
            NotifyStateChanged();
        }
    }

    public void SetSource(ContentSource source)
    {
        bool modrinth = source is ContentSource.Modrinth or ContentSource.All;
        bool curseforge = source is ContentSource.CurseForge or ContentSource.All;

        _updating = true;
        if (source != ContentSource.Plugin) ProviderId = null;
        IsModrinthSelected = modrinth;
        IsCurseForgeSelected = curseforge;
        SelectedSource = source;
        _updating = false;

        NotifyStateChanged();
    }

    public void NotifyStateChanged()
    {
        foreach (var item in Providers) item.IsSelected = IsAllSource || item.Id == ProviderId;
        OnPropertyChanged(nameof(SelectedSource));
        OnPropertyChanged(nameof(IsAllSource));
        OnPropertyChanged(nameof(IsModrinthOnly));
        OnPropertyChanged(nameof(IsCurseForgeOnly));
        OnPropertyChanged(nameof(ButtonText));
    }
}
