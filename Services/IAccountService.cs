using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ZenithLauncher.Models;

namespace ZenithLauncher.Services;

public interface IAccountService
{
    IReadOnlyList<AccountModel> GetAccounts();
    AccountModel? GetActiveAccount();
    void SetActiveAccount(string accountId);
    AccountModel AddOfflineAccount(string username);
    Task<AccountModel> AddOfflineAccountAsync(string username);
    /// <summary>Explicit browser sign-in with the Microsoft account chooser. Never performs silent refresh.</summary>
    Task<AccountModel> AuthenticateMicrosoftAsync(CancellationToken ct = default);
    /// <summary>Ely.by OAuth2 sign-in through the system browser.</summary>
    Task<AccountModel> AuthenticateElyByOAuthAsync(CancellationToken ct = default);
    /// <summary>Silent startup maintenance: renew stored sessions via refresh tokens. Returns renewed count.</summary>
    Task<int> RefreshAllSessionsAsync(CancellationToken ct = default);
    void RemoveAccount(string accountId);
    void ReorderAccounts(string sourceId, string targetId, bool dropAfter);
}
