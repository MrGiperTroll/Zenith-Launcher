using System;

namespace ZenithLauncher.Models;

// Network data only: no dispatcher, image ownership or UI actions.
public sealed record ModrinthAuthorData
{
    public string Id { get; init; } = "";
    public string Username { get; init; } = "";
    public string Name { get; init; } = "";
    public string Bio { get; init; } = "";
    public string AvatarUrl { get; init; } = "";
    public DateTime Created { get; init; }
    public string Role { get; init; } = "developer";
}