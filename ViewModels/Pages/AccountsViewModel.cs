using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.ViewModels.Common;

namespace ZenithLauncher.ViewModels.Pages;

public partial class AccountsViewModel : ViewModelBase, IDisposable
{
    private readonly IAccountService _accountService;
    private CancellationTokenSource? _authCts;
    private bool _authCancelledByUser;
    private bool _disposed;

    public event Action? AccountStateChanged;
    public Action<string>? OnStatusMessage;

    public ObservableCollection<AccountModel> Accounts { get; } = new();
    public ObservableCollection<AccountRow> AccountRows { get; } = new();

    [ObservableProperty]
    private AccountModel? _selectedAccount;

    [ObservableProperty]
    private string _activeAccountName = "Steve";

    [ObservableProperty]
    private string _activeAccountType = "Offline";

    [ObservableProperty]
    private string _newOfflineUsername = string.Empty;

    [ObservableProperty]
    private bool _hasNoAccounts;

    [ObservableProperty]
    private bool _isOfflinePanelOpen;

    [ObservableProperty]
    private bool _isAccountsBusy;

    [ObservableProperty]
    private string _authErrorText = string.Empty;

    [ObservableProperty]
    private string _authStatusText = string.Empty;

    public AccountRow? ActiveAccountRow
    {
        get
        {
            foreach (var r in AccountRows)
            {
                if (r.IsActive) return r;
            }
            return null;
        }
    }

    public AccountsViewModel(IAccountService accountService)
    {
        _accountService = accountService;
    }

    public void ReorderAccount(string sourceId, string targetId, bool dropAfter, bool save = true)
    {
        if (IsAccountsBusy || _disposed) return;

        if (save)
        {
            try
            {
                _accountService.ReorderAccounts(sourceId, targetId, dropAfter);
            }
            catch (Exception ex)
            {
                LauncherLog.Error("Failed to persist account order", ex);
                var detail = string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message;
                AuthErrorText = detail;
                return;
            }
        }

        var row = AccountRows.FirstOrDefault(r => r.Model.Id == sourceId);
        var targetRow = AccountRows.FirstOrDefault(r => r.Model.Id == targetId);
        if (row != null && targetRow != null && row != targetRow)
        {
            AccountRows.Remove(row);
            int targetIdx = AccountRows.IndexOf(targetRow);
            int insertIdx = dropAfter ? targetIdx + 1 : targetIdx;
            if (insertIdx < 0) insertIdx = 0;
            if (insertIdx > AccountRows.Count) insertIdx = AccountRows.Count;
            AccountRows.Insert(insertIdx, row);
        }

        var acc = Accounts.FirstOrDefault(a => a.Id == sourceId);
        var targetAcc = Accounts.FirstOrDefault(a => a.Id == targetId);
        if (acc != null && targetAcc != null && acc != targetAcc)
        {
            Accounts.Remove(acc);
            int targetIdx = Accounts.IndexOf(targetAcc);
            int insertIdx = dropAfter ? targetIdx + 1 : targetIdx;
            if (insertIdx < 0) insertIdx = 0;
            if (insertIdx > Accounts.Count) insertIdx = Accounts.Count;
            Accounts.Insert(insertIdx, acc);
        }
    }

    public void RefreshAccounts()
    {
        var allAccs = _accountService.GetAccounts();
        Accounts.Clear();
        foreach (var acc in allAccs)
            Accounts.Add(acc);

        var activeAcc = _accountService.GetActiveAccount();
        ActiveAccountName = activeAcc?.Username ?? "Steve";
        ActiveAccountType = activeAcc?.Type.ToString() ?? "Offline";
        SelectedAccount = Accounts.FirstOrDefault(a => a.Id == activeAcc?.Id);

        foreach (var r in AccountRows)
        {
            r.Dispose();
        }
        AccountRows.Clear();
        foreach (var acc in allAccs)
        {
            var row = new AccountRow(acc) { IsActive = activeAcc != null && acc.Id == activeAcc.Id };
            AccountRows.Add(row);
            _ = row.LoadHeadAsync();
        }
        HasNoAccounts = AccountRows.Count == 0;
        OnPropertyChanged(nameof(ActiveAccountRow));

        AccountStateChanged?.Invoke();
    }

    [RelayCommand]
    public void SwitchAccount(AccountModel? account)
    {
        if (account == null || IsAccountsBusy || _disposed) return;
        UpdateAccounts(() => _accountService.SetActiveAccount(account.Id));
    }

    [RelayCommand]
    public void DeleteAccount(AccountModel? account)
    {
        if (account == null || IsAccountsBusy || _disposed) return;
        UpdateAccounts(() => _accountService.RemoveAccount(account.Id));
    }

    [RelayCommand]
    public void ShowOfflinePanel() => IsOfflinePanelOpen = true;

    [RelayCommand]
    public void CancelOfflinePanel() => IsOfflinePanelOpen = false;

    [RelayCommand]
    public async Task AddOfflineAccountAsync()
    {
        if (IsAccountsBusy || _disposed || string.IsNullOrWhiteSpace(NewOfflineUsername)) return;
        IsAccountsBusy = true;
        try
        {
            AuthErrorText = "";
            AuthStatusText = "";
            var acc = await _accountService.AddOfflineAccountAsync(NewOfflineUsername.Trim());
            if (_disposed) return;
            _accountService.SetActiveAccount(acc.Id);
            NewOfflineUsername = "";
            IsOfflinePanelOpen = false;
            RefreshAccounts();
        }
        catch (OperationCanceledException) { RefreshAccounts(); }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to add offline account", ex);
            if (!_disposed)
            {
                AuthErrorText = string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message;
                OnStatusMessage?.Invoke(AuthErrorText);
            }
        }
        finally { IsAccountsBusy = false; }
    }

    [ObservableProperty] private bool _isDeleteConfirmOpen;
    [ObservableProperty] private AccountModel? _pendingDeleteAccount;
    public string PendingDeleteAccountName => PendingDeleteAccount?.Username ?? string.Empty;

    [RelayCommand]
    public void RequestDeleteAccount(AccountModel? account)
    {
        if (account == null || IsAccountsBusy || _disposed) return;
        PendingDeleteAccount = account;
        OnPropertyChanged(nameof(PendingDeleteAccountName));
        IsDeleteConfirmOpen = true;
    }

    [RelayCommand]
    public void CancelDeleteAccount()
    {
        IsDeleteConfirmOpen = false;
        PendingDeleteAccount = null;
        OnPropertyChanged(nameof(PendingDeleteAccountName));
    }

    [RelayCommand]
    public void ConfirmDeleteAccount()
    {
        if (PendingDeleteAccount != null)
        {
            DeleteAccount(PendingDeleteAccount);
        }
        IsDeleteConfirmOpen = false;
        PendingDeleteAccount = null;
        OnPropertyChanged(nameof(PendingDeleteAccountName));
    }

    [RelayCommand]
    public void CancelAuth()
    {
        _authCancelledByUser = true;
        try { _authCts?.Cancel(); }
        catch (ObjectDisposedException) { }
        AuthErrorText = "";
        AuthStatusText = "";
    }

    public void ResetAuthUiState()
    {
        CancelAuth();
    }

    private void UpdateAccounts(Action change)
    {
        IsAccountsBusy = true;
        try
        {
            AuthErrorText = "";
            AuthStatusText = "";
            change();
            RefreshAccounts();
        }
        catch (OperationCanceledException) { RefreshAccounts(); }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to update accounts", ex);
            if (!_disposed)
            {
                AuthErrorText = string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message;
                OnStatusMessage?.Invoke(AuthErrorText);
            }
        }
        finally { IsAccountsBusy = false; }
    }

    [RelayCommand]
    public Task LoginElyByAsync() => SignInAsync(AccountType.ElyBy);

    [RelayCommand]
    public Task LoginMicrosoftAsync() => SignInAsync(AccountType.Microsoft);

    private async Task SignInAsync(AccountType provider)
    {
        if (IsAccountsBusy || _disposed) return;
        bool microsoft = provider == AccountType.Microsoft;
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        _authCancelledByUser = false;
        _authCts = cts;
        IsAccountsBusy = true;
        try
        {
            AuthErrorText = "";
            AuthStatusText = "";
            OnStatusMessage?.Invoke(microsoft ? L10n.T("acc_status_ms_signing") : L10n.T("acc_status_ely_browser"));
            var account = microsoft
                ? await _accountService.AuthenticateMicrosoftAsync(cts.Token)
                : await _accountService.AuthenticateElyByOAuthAsync(cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            if (microsoft) _accountService.SetActiveAccount(account.Id);
            RefreshAccounts();
            OnStatusMessage?.Invoke(microsoft ? L10n.T("acc_status_ms_added") : L10n.T("acc_status_ely_added"));
        }
        catch (OperationCanceledException ex) when (!IsTimeoutException(ex) && !(cts.IsCancellationRequested && !_authCancelledByUser))
        {
            if (!_disposed)
            {
                var msg = L10n.T("acc_status_cancelled");
                AuthStatusText = msg;
                OnStatusMessage?.Invoke(msg);
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Error(microsoft ? "Microsoft login failed" : "Ely.by login failed", ex);
            if (_disposed || (cts.IsCancellationRequested && _authCancelledByUser)) return;
            AuthStatusText = "";
            var timedOut = IsTimeoutException(ex) || (ex is OperationCanceledException && cts.IsCancellationRequested && !_authCancelledByUser);
            var detail = string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message;
            AuthErrorText = ex is HttpRequestException || timedOut
                ? L10n.T("acc_status_conn_unreachable")
                : string.Format(microsoft ? L10n.T("acc_status_ms_failed") : L10n.T("acc_status_ely_failed"), detail);
            OnStatusMessage?.Invoke(AuthErrorText);
        }
        finally
        {
            _authCts = null;
            IsAccountsBusy = false;
        }
    }

    private static bool IsTimeoutException(Exception ex)
    {
        for (var cur = ex; cur != null; cur = cur.InnerException)
        {
            if (cur is TimeoutException)
                return true;
        }
        return false;
    }

    public void Dispose()
    {
        _disposed = true;
        CancelAuth();
        CancelSkinLoad();
        foreach (var r in AccountRows)
            r.Dispose();
        AccountRows.Clear();
        ClearCapes();
        foreach (var s in SavedSkins)
            s.Dispose();
        SavedSkins.Clear();
        Accounts.Clear();
    }
}
