using System;

namespace ZenithLauncher.Models;

public enum AccountType
{
    Offline,
    Microsoft,
    ElyBy
}

public class AccountModel
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Username { get; set; } = "Player";
    public string Uuid { get; set; } = Guid.NewGuid().ToString("N");
    public string AccessToken { get; set; } = string.Empty;
    /// <summary>OAuth refresh token (Microsoft) - encrypted at rest like AccessToken.</summary>
    public string RefreshToken { get; set; } = string.Empty;
    public DateTimeOffset? AccessTokenExpiresAtUtc { get; set; }
    public AccountType Type { get; set; } = AccountType.Offline;

    internal bool IsSessionExpiredOrExpiring(DateTimeOffset? nowUtc = null, TimeSpan? refreshAhead = null)
    {
        if (Type == AccountType.Offline || string.IsNullOrWhiteSpace(RefreshToken))
            return false;

        if (AccessTokenExpiresAtUtc is not { } expiresAt)
            return true;

        var now = nowUtc ?? DateTimeOffset.UtcNow;
        return expiresAt <= now + (refreshAhead ?? TimeSpan.FromMinutes(5));
    }
}
