using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ZenithLauncher.Models;

namespace ZenithLauncher.Services;

internal interface IMicrosoftSignIn
{
    Task<MicrosoftAuthService.MsAuthResult> AuthenticateAsync(CancellationToken ct);
    Task<MicrosoftAuthService.MsAuthResult> RefreshAsync(string refreshToken, CancellationToken ct);
}

internal interface IElySignIn
{
    Task<ElyAuthService.ElyOAuthResult> AuthenticateAsync(CancellationToken ct);
    Task<ElyAuthService.TokenResponse> RefreshTokensAsync(string refreshToken, CancellationToken ct);
}

public class AccountService : IAccountService
{
    internal Plugins.PluginOperations? Operations { get; set; }
    private readonly string _accountsFilePath;
    private readonly IElySignIn _elyAuth;
    private readonly IMicrosoftSignIn _msAuth;
    private readonly Func<string, string> _encryptToken;
    private readonly object _lock = new();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _refreshLocks = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _lastRefreshedUtc = new(StringComparer.Ordinal);
    private readonly HashSet<string> _undecryptableAccessTokens = new(StringComparer.Ordinal);
    private readonly HashSet<string> _undecryptableRefreshTokens = new(StringComparer.Ordinal);
    private List<AccountModel> _accounts = new();
    private string? _activeAccountId;
    private bool _loadFailure;
    private string? _loadFailureReason;

    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("ZenithLauncher_v1");

    public AccountService() : this(new MicrosoftAuthService()) { }

    internal AccountService(IMicrosoftSignIn signIn, IElySignIn? elySignIn = null, Func<string, string>? encryptToken = null)
    {
        _msAuth = signIn;
        _elyAuth = elySignIn ?? new ElyAuthService();
        _encryptToken = encryptToken ?? DefaultEncryptToken;
        var baseDir = ZenithPaths.AppDataDir;
        Directory.CreateDirectory(baseDir);
        _accountsFilePath = ZenithPaths.AccountsFilePath;
        LoadAccounts();
    }

    public IReadOnlyList<AccountModel> GetAccounts()
    {
        lock (_lock)
        {
            return _accounts.Select(SanitizeAccountForReturnLocked).ToList().AsReadOnly();
        }
    }

    public AccountModel? GetActiveAccount()
    {
        lock (_lock)
        {
            var active = _accounts.FirstOrDefault(a => a.Id == _activeAccountId) ?? _accounts.FirstOrDefault();
            return active == null ? null : SanitizeAccountForReturnLocked(active);
        }
    }

    // Never expose raw DPAPI ciphertext as a usable token while keeping the stored ciphertext intact on disk.
    private AccountModel SanitizeAccountForReturnLocked(AccountModel account)
    {
        var undecAccess = _undecryptableAccessTokens.Contains(account.Id);
        var undecRefresh = _undecryptableRefreshTokens.Contains(account.Id);

        return new AccountModel
        {
            Id = account.Id,
            Username = account.Username,
            Uuid = account.Uuid,
            AccessToken = undecAccess ? string.Empty : account.AccessToken,
            RefreshToken = undecRefresh ? string.Empty : account.RefreshToken,
            AccessTokenExpiresAtUtc = undecAccess ? DateTimeOffset.MinValue : account.AccessTokenExpiresAtUtc,
            Type = account.Type
        };
    }

    public void SetActiveAccount(string accountId)
    {
        var previous = GetActiveAccount()?.Id ?? "";
        if (previous == accountId) return;
        var op = Operations?.Begin(PluginApi.PluginOperationKind.AccountSwitch, subject: previous, value: accountId);
        lock (_lock)
        {
            EnsureAccountsWritableLocked();
            if (op != null && _accounts.Any(a => a.Id == op.Value)) accountId = op.Value;
            if (op != null && !_accounts.Any(a => a.Id == accountId)) return;
            var prevActive = _activeAccountId;
            _activeAccountId = accountId;
            try
            {
                SaveAccountsLocked();
            }
            catch
            {
                _activeAccountId = prevActive;
                throw;
            }
        }
        if (op != null) Operations?.Complete(op with { Value = accountId });
    }

    internal static string CreateOfflineUuid(string username)
    {
        var bytes = MD5.HashData(Encoding.UTF8.GetBytes($"OfflinePlayer:{username}"));
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x30); // UUID version 3
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80); // RFC 4122 variant
        return Convert.ToHexStringLower(bytes);
    }

    public AccountModel AddOfflineAccount(string username)
    {
        var account = new AccountModel
        {
            Username = username,
            Type = AccountType.Offline,
            Uuid = CreateOfflineUuid(username),
            AccessToken = "offline_token"
        };
        return AddAndActivate(account);
    }

    public Task<AccountModel> AddOfflineAccountAsync(string username) =>
        Task.FromResult(AddOfflineAccount(username));

    public async Task<AccountModel> AuthenticateMicrosoftAsync(CancellationToken ct = default)
    {
        // Startup renewal belongs exclusively to RefreshAllSessionsAsync.
        ct.ThrowIfCancellationRequested();
        LauncherLog.Info("MS auth: starting interactive system-browser login...");
        var result = await _msAuth.AuthenticateAsync(ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        LauncherLog.Info($"MS auth: signed in as {result.Username}.");
        return ReplaceAccount(result.Username, AccountType.Microsoft, result);
    }

    private AccountModel ReplaceAccount(string username, AccountType type, MicrosoftAuthService.MsAuthResult result)
    {
        var account = new AccountModel
        {
            Username = username,
            Uuid = result.Uuid,
            AccessToken = result.AccessToken,
            RefreshToken = result.RefreshToken,
            AccessTokenExpiresAtUtc = result.AccessTokenExpiresAtUtc,
            Type = type
        };

        return AddAndActivate(account);
    }

    public async Task<AccountModel> AuthenticateElyByOAuthAsync(CancellationToken ct = default)
    {
        var result = await _elyAuth.AuthenticateAsync(ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();

        var account = new AccountModel
        {
            Username = result.Username,
            Uuid = result.Uuid,
            AccessToken = result.AccessToken,
            RefreshToken = string.IsNullOrEmpty(result.RefreshToken) ? "" : result.RefreshToken,
            AccessTokenExpiresAtUtc = result.AccessTokenExpiresAtUtc,
            Type = AccountType.ElyBy
        };

        return AddAndActivate(account);
    }

    private AccountModel AddAndActivate(AccountModel account)
    {
        var op = Operations?.Begin(PluginApi.PluginOperationKind.AccountSwitch, subject: GetActiveAccount()?.Id ?? "", value: account.Id);
        string active;
        AccountModel snapshot;
        lock (_lock)
        {
            EnsureAccountsWritableLocked();
            var prevAccounts = _accounts.ToList();
            var prevActive = _activeAccountId;
            var prevUndecAccess = new HashSet<string>(_undecryptableAccessTokens, StringComparer.Ordinal);
            var prevUndecRefresh = new HashSet<string>(_undecryptableRefreshTokens, StringComparer.Ordinal);

            List<string>? removedIds = null;
            if (account.Type != AccountType.Offline)
            {
                removedIds = _accounts
                    .Where(a => MatchesExistingNonOffline(a, account))
                    .Select(a => a.Id)
                    .ToList();
                _accounts.RemoveAll(a => MatchesExistingNonOffline(a, account));
            }
            _accounts.Add(account);
            _undecryptableAccessTokens.Remove(account.Id);
            _undecryptableRefreshTokens.Remove(account.Id);
            active = _activeAccountId = op != null && _accounts.Any(a => a.Id == op.Value) ? op.Value : account.Id;
            try
            {
                SaveAccountsLocked();
            }
            catch
            {
                _accounts = prevAccounts;
                _activeAccountId = prevActive;
                _undecryptableAccessTokens.Clear();
                _undecryptableAccessTokens.UnionWith(prevUndecAccess);
                _undecryptableRefreshTokens.Clear();
                _undecryptableRefreshTokens.UnionWith(prevUndecRefresh);
                throw;
            }

            if (removedIds != null)
            {
                foreach (var id in removedIds)
                {
                    if (id == account.Id) continue;
                    _undecryptableAccessTokens.Remove(id);
                    _undecryptableRefreshTokens.Remove(id);
                    _refreshLocks.TryRemove(id, out _);
                    _lastRefreshedUtc.TryRemove(id, out _);
                }
            }
            snapshot = SanitizeAccountForReturnLocked(account);
        }
        if (op != null) Operations?.Complete(op with { Value = active });
        return snapshot;
    }

    private static bool MatchesExistingNonOffline(AccountModel existing, AccountModel incoming)
    {
        if (existing.Type != incoming.Type)
            return false;

        if (!string.IsNullOrWhiteSpace(incoming.Uuid) && !string.IsNullOrWhiteSpace(existing.Uuid))
            return string.Equals(existing.Uuid, incoming.Uuid, StringComparison.OrdinalIgnoreCase);

        return string.Equals(existing.Username, incoming.Username, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Silent startup maintenance: renew expired sessions for every stored
    /// account that has a refresh token (Microsoft and Ely.by), so returning
    /// users never see a browser popup. Returns the number of renewed accounts.
    /// </summary>
    public async Task<int> RefreshAllSessionsAsync(CancellationToken ct = default)
    {
        List<string> accountIds;
        lock (_lock)
        {
            accountIds = _accounts
                .Where(a => a.Type != AccountType.Offline &&
                            !string.IsNullOrEmpty(a.RefreshToken) &&
                            !_undecryptableRefreshTokens.Contains(a.Id))
                .Select(a => a.Id)
                .ToList();
        }

        var renewed = 0;
        foreach (var accountId in accountIds)
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                if (await RefreshAccountCoreAsync(accountId, skipIfRecentlyRefreshed: true, ct).ConfigureAwait(false))
                    renewed++;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                string username;
                AccountType type;
                lock (_lock)
                {
                    var current = _accounts.FirstOrDefault(a => a.Id == accountId);
                    username = current?.Username ?? accountId;
                    type = current?.Type ?? AccountType.Offline;
                }
                LauncherLog.Error($"Silent session refresh failed for '{username}' ({type}) - re-login required on next use.", ex);
            }
        }

        if (renewed > 0)
            LauncherLog.Info($"Silent session refresh: {renewed} account(s) renewed.");
        return renewed;
    }

    public async Task<AccountModel?> EnsureSessionFreshAsync(string accountId, bool forceRefresh = false, CancellationToken ct = default)
    {
        AccountModel? current;
        bool accessUndecryptable;
        bool refreshUndecryptable;
        lock (_lock)
        {
            current = _accounts.FirstOrDefault(a => a.Id == accountId);
            if (current == null)
                return null;
            accessUndecryptable = _undecryptableAccessTokens.Contains(accountId);
            refreshUndecryptable = _undecryptableRefreshTokens.Contains(accountId);
            if (current.Type == AccountType.Offline || string.IsNullOrWhiteSpace(current.RefreshToken) || refreshUndecryptable)
                return SanitizeAccountForReturnLocked(current);
            if (!forceRefresh && !accessUndecryptable && !current.IsSessionExpiredOrExpiring())
                return SanitizeAccountForReturnLocked(current);
        }

        var gate = _refreshLocks.GetOrAdd(accountId, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            lock (_lock)
            {
                current = _accounts.FirstOrDefault(a => a.Id == accountId);
                if (current == null)
                    return null;
                accessUndecryptable = _undecryptableAccessTokens.Contains(accountId);
                refreshUndecryptable = _undecryptableRefreshTokens.Contains(accountId);
                if (current.Type == AccountType.Offline || string.IsNullOrWhiteSpace(current.RefreshToken) || refreshUndecryptable)
                    return SanitizeAccountForReturnLocked(current);
                current = SanitizeAccountForReturnLocked(current);
            }

            if (!forceRefresh && !accessUndecryptable &&
                _lastRefreshedUtc.TryGetValue(accountId, out var refreshedAt) &&
                DateTimeOffset.UtcNow - refreshedAt < TimeSpan.FromMinutes(2))
            {
                return current;
            }

            if (!forceRefresh && !accessUndecryptable && !current.IsSessionExpiredOrExpiring())
                return current;

            try
            {
                await RefreshSingleAccountLockedAsync(current.Id, current.Type, current.RefreshToken, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException &&
                                       !accessUndecryptable &&
                                       current.AccessTokenExpiresAtUtc is { } exp &&
                                       exp > DateTimeOffset.UtcNow.AddMinutes(1))
            {
                LauncherLog.Warn($"Pre-launch session refresh failed for '{current.Username}', using unexpired cached token: {ex.Message}");
            }

            lock (_lock)
            {
                var updated = _accounts.FirstOrDefault(a => a.Id == accountId);
                return updated == null ? null : SanitizeAccountForReturnLocked(updated);
            }
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<bool> RefreshAccountCoreAsync(string accountId, bool skipIfRecentlyRefreshed, CancellationToken ct)
    {
        var gate = _refreshLocks.GetOrAdd(accountId, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (skipIfRecentlyRefreshed &&
                _lastRefreshedUtc.TryGetValue(accountId, out var refreshedAt) &&
                DateTimeOffset.UtcNow - refreshedAt < TimeSpan.FromMinutes(2))
            {
                return false;
            }

            AccountModel? acc;
            lock (_lock)
            {
                acc = _accounts.FirstOrDefault(a => a.Id == accountId);
                if (acc == null || acc.Type == AccountType.Offline || string.IsNullOrWhiteSpace(acc.RefreshToken) ||
                    _undecryptableRefreshTokens.Contains(acc.Id))
                {
                    return false;
                }
                acc = SanitizeAccountForReturnLocked(acc);
            }

            return await RefreshSingleAccountLockedAsync(acc.Id, acc.Type, acc.RefreshToken, ct).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<bool> RefreshSingleAccountLockedAsync(string accountId, AccountType type, string refreshToken, CancellationToken ct)
    {
        switch (type)
        {
            case AccountType.Microsoft:
            {
                var r = await _msAuth.RefreshAsync(refreshToken, ct).ConfigureAwait(false);
                if (UpdateSessionTokens(accountId, r.AccessToken, r.RefreshToken, r.AccessTokenExpiresAtUtc))
                {
                    _lastRefreshedUtc[accountId] = DateTimeOffset.UtcNow;
                    return true;
                }
                return false;
            }
            case AccountType.ElyBy:
            {
                var t = await _elyAuth.RefreshTokensAsync(refreshToken, ct).ConfigureAwait(false);
                if (UpdateSessionTokens(accountId, t.AccessToken, t.RefreshToken ?? refreshToken, t.AccessTokenExpiresAtUtc))
                {
                    _lastRefreshedUtc[accountId] = DateTimeOffset.UtcNow;
                    return true;
                }
                return false;
            }
            default:
                return false;
        }
    }

    private bool UpdateSessionTokens(string accountId, string accessToken, string? refreshToken, DateTimeOffset? expiresAtUtc)
    {
        lock (_lock)
        {
            var acc = _accounts.FirstOrDefault(a => a.Id == accountId);
            if (acc == null) return false;

            EnsureAccountsWritableLocked();
            var prevAccess = acc.AccessToken;
            var prevRefresh = acc.RefreshToken;
            var prevExpiry = acc.AccessTokenExpiresAtUtc;
            var hadUndecAccess = _undecryptableAccessTokens.Remove(accountId);
            var hadUndecRefresh = !string.IsNullOrEmpty(refreshToken) && _undecryptableRefreshTokens.Remove(accountId);

            acc.AccessToken = accessToken;
            if (!string.IsNullOrEmpty(refreshToken))
                acc.RefreshToken = refreshToken;
            acc.AccessTokenExpiresAtUtc = expiresAtUtc;
            try
            {
                // Persist without touching the active-account pointer.
                SaveAccountsLocked();
            }
            catch
            {
                acc.AccessToken = prevAccess;
                acc.RefreshToken = prevRefresh;
                acc.AccessTokenExpiresAtUtc = prevExpiry;
                if (hadUndecAccess) _undecryptableAccessTokens.Add(accountId);
                if (hadUndecRefresh) _undecryptableRefreshTokens.Add(accountId);
                throw;
            }
            return true;
        }
    }

    public void RemoveAccount(string accountId)
    {
        var op = GetActiveAccount()?.Id == accountId ? Operations?.Begin(PluginApi.PluginOperationKind.AccountSwitch,
            subject: accountId, value: GetAccounts().FirstOrDefault(a => a.Id != accountId)?.Id ?? "") : null;
        lock (_lock)
        {
            var acc = _accounts.FirstOrDefault(a => a.Id == accountId);
            if (acc != null)
            {
                EnsureAccountsWritableLocked();
                var prevAccounts = _accounts.ToList();
                var prevActive = _activeAccountId;
                _accounts.Remove(acc);
                if (_activeAccountId == accountId)
                    _activeAccountId = op != null && _accounts.Any(a => a.Id == op.Value) ? op.Value : _accounts.FirstOrDefault()?.Id;
                try
                {
                    SaveAccountsLocked();
                }
                catch
                {
                    _accounts = prevAccounts;
                    _activeAccountId = prevActive;
                    throw;
                }
                _undecryptableAccessTokens.Remove(accountId);
                _undecryptableRefreshTokens.Remove(accountId);
                _refreshLocks.TryRemove(accountId, out _);
                _lastRefreshedUtc.TryRemove(accountId, out _);
            }
            else return;
        }
        if (op != null) Operations?.Complete(op with { Value = GetActiveAccount()?.Id ?? "" });
    }

    public void ReorderAccounts(string sourceId, string targetId, bool dropAfter)
    {
        lock (_lock)
        {
            var source = _accounts.FirstOrDefault(a => a.Id == sourceId);
            var target = _accounts.FirstOrDefault(a => a.Id == targetId);
            if (source == null || target == null || source == target) return;

            EnsureAccountsWritableLocked();
            var prevAccounts = _accounts.ToList();
            _accounts.Remove(source);
            int targetIdx = _accounts.IndexOf(target);
            if (targetIdx < 0)
            {
                _accounts.Add(source);
            }
            else
            {
                int insertIdx = dropAfter ? targetIdx + 1 : targetIdx;
                if (insertIdx < 0) insertIdx = 0;
                if (insertIdx > _accounts.Count) insertIdx = _accounts.Count;
                _accounts.Insert(insertIdx, source);
            }
            try
            {
                SaveAccountsLocked();
            }
            catch
            {
                _accounts = prevAccounts;
                throw;
            }
        }
    }

    private void LoadAccounts()
    {
        lock (_lock)
        {
            _loadFailure = false;
            _loadFailureReason = null;
            _undecryptableAccessTokens.Clear();
            _undecryptableRefreshTokens.Clear();

            if (!File.Exists(_accountsFilePath)) return;

            try
            {
                var json = File.ReadAllText(_accountsFilePath);
                AccountsStore? store = null;
                var trimmed = json.TrimStart();
                if (trimmed.StartsWith("["))
                {
                    var legacyList = JsonSerializer.Deserialize(json, LauncherJsonContext.Default.ListAccountModel);
                    if (legacyList != null)
                    {
                        store = new AccountsStore
                        {
                            Accounts = legacyList,
                            ActiveAccountId = legacyList.FirstOrDefault()?.Id
                        };
                    }
                }
                else
                {
                    store = JsonSerializer.Deserialize(json, LauncherJsonContext.Default.AccountsStore);
                }

                if (store == null)
                    throw new JsonException("Accounts file deserialized to null.");

                _accounts = store.Accounts ?? new();
                _activeAccountId = store.ActiveAccountId ?? _accounts.FirstOrDefault()?.Id;

                // Decrypt tokens (skip offline placeholders to avoid startup FormatException overhead)
                foreach (var acc in _accounts)
                {
                    if (acc.Type == AccountType.Offline) continue;
                    acc.AccessToken = TryDecrypt(acc.AccessToken, acc.Username, out var accessFailed);
                    if (accessFailed) _undecryptableAccessTokens.Add(acc.Id);
                    acc.RefreshToken = TryDecrypt(acc.RefreshToken, acc.Username, out var refreshFailed);
                    if (refreshFailed) _undecryptableRefreshTokens.Add(acc.Id);
                }
            }
            catch (FileNotFoundException)
            {
                return;
            }
            catch (DirectoryNotFoundException)
            {
                return;
            }
            catch (JsonException ex)
            {
                _accounts = new();
                _activeAccountId = null;
                var backupPath = $"{_accountsFilePath}.{Guid.NewGuid():N}.bak";
                try
                {
                    File.Copy(_accountsFilePath, backupPath, overwrite: false);
                    LauncherLog.Error($"Accounts file was corrupted; preserved original backup at '{backupPath}'.", ex);
                }
                catch (Exception backupEx)
                {
                    _loadFailure = true;
                    _loadFailureReason = $"Accounts file '{_accountsFilePath}' is corrupted and could not be backed up: {backupEx.Message}";
                    LauncherLog.Error(_loadFailureReason, ex);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _accounts = new();
                _activeAccountId = null;
                _loadFailure = true;
                _loadFailureReason = $"Accounts file '{_accountsFilePath}' could not be read ({ex.Message}); refusing to overwrite it.";
                LauncherLog.Error(_loadFailureReason, ex);
            }
            catch (Exception ex)
            {
                _accounts = new();
                _activeAccountId = null;
                _loadFailure = true;
                _loadFailureReason = $"Unexpected error reading accounts file '{_accountsFilePath}' ({ex.Message}); refusing to overwrite it.";
                LauncherLog.Error(_loadFailureReason, ex);
            }
        }
    }

    private void EnsureAccountsWritableLocked()
    {
        if (_loadFailure)
            throw new InvalidOperationException(_loadFailureReason ?? "Accounts file could not be loaded safely; refusing to overwrite existing accounts.");
    }

    private void SaveAccountsLocked()
    {
        EnsureAccountsWritableLocked();

        // Serialize with encrypted tokens (caller must hold _lock).
        // Tokens that failed decryption on load stay verbatim so ciphertext is never double-encrypted.
        var clone = _accounts.Select(a => new AccountModel
        {
            Id = a.Id,
            Username = a.Username,
            Uuid = a.Uuid,
            AccessToken = a.Type != AccountType.Offline && !string.IsNullOrEmpty(a.AccessToken) && !_undecryptableAccessTokens.Contains(a.Id)
                ? _encryptToken(a.AccessToken)
                : a.AccessToken,
            RefreshToken = a.Type != AccountType.Offline && !string.IsNullOrEmpty(a.RefreshToken) && !_undecryptableRefreshTokens.Contains(a.Id)
                ? _encryptToken(a.RefreshToken)
                : a.RefreshToken,
            AccessTokenExpiresAtUtc = a.AccessTokenExpiresAtUtc,
            Type = a.Type
        }).ToList();

        var storeToSave = new AccountsStore
        {
            Accounts = clone,
            ActiveAccountId = _activeAccountId
        };

        var json = JsonSerializer.Serialize(storeToSave, LauncherJsonContext.Default.AccountsStore);
        AtomicFileWriter.WriteAllText(_accountsFilePath, json);
    }

    private static string TryDecrypt(string value, string username, out bool failed)
    {
        failed = false;
        if (string.IsNullOrEmpty(value)) return value;
        try
        {
            var encrypted = Convert.FromBase64String(value);
            var decrypted = ProtectedData.Unprotect(encrypted, Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(decrypted);
        }
        catch (Exception ex)
        {
            failed = true;
            LauncherLog.Error($"Failed to decrypt token for account '{username}' (leaving as-is)", ex);
            return value;
        }
    }

    private static string DefaultEncryptToken(string token)
    {
        try
        {
            var plaintext = Encoding.UTF8.GetBytes(token);
            var encrypted = ProtectedData.Protect(plaintext, Entropy, DataProtectionScope.CurrentUser);
            return Convert.ToBase64String(encrypted);
        }
        catch (Exception ex)
        {
            LauncherLog.Error("DPAPI encryption failed; refusing to store account token as plaintext.", ex);
            throw new InvalidOperationException("Failed to encrypt account token securely.", ex);
        }
    }
}
