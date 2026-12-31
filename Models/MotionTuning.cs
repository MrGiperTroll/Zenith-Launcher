using System;

namespace ZenithLauncher.Models;

/// <summary>Immutable, bounded user motion preferences. Percentages measure response, not duration.</summary>
public sealed record MotionTuning
{
    public const int MinimumSpeed = 70;
    public const int MaximumSpeed = 150;
    public const int MinimumInertia = 0;
    public const int MaximumInertia = 150;
    public static MotionTuning Default { get; } = new();

    public int NavigationSpeed { get; init; } = 100;
    public int CatalogSpeed { get; init; } = 100;
    public int FeedbackSpeed { get; init; } = 100;
    public int NavigationInertia { get; init; } = 100;
    public int CatalogInertia { get; init; } = 100;
    public int ScrollSpeed { get; init; } = 100;

    public static MotionTuning Normalize(MotionTuning? value)
    {
        var source = value ?? Default;
        return source with
        {
            NavigationSpeed = Speed(source.NavigationSpeed),
            CatalogSpeed = Speed(source.CatalogSpeed),
            FeedbackSpeed = Speed(source.FeedbackSpeed),
            NavigationInertia = Math.Clamp(source.NavigationInertia, MinimumInertia, MaximumInertia),
            CatalogInertia = Math.Clamp(source.CatalogInertia, MinimumInertia, MaximumInertia),
            ScrollSpeed = Speed(source.ScrollSpeed)
        };
    }

    private static int Speed(int value) => Math.Clamp(value, MinimumSpeed, MaximumSpeed);
}