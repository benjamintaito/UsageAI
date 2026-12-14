namespace UsageAI.Presentation;

/// <summary>How close a window is to its limit; the UI maps each band to a colour.</summary>
public enum UsageBand
{
    /// <summary>Below 70% used.</summary>
    Normal,

    /// <summary>From 70% used.</summary>
    Warning,

    /// <summary>From 90% used.</summary>
    Critical,
}

public static class UsageBands
{
    public static UsageBand For(double usedFraction) => usedFraction switch
    {
        < 0.7 => UsageBand.Normal,
        < 0.9 => UsageBand.Warning,
        _ => UsageBand.Critical,
    };
}
