namespace MultiTarget;

/// <summary>The target framework this assembly was compiled for.</summary>
public static class BuiltFor
{
    /// <summary>Gets the target framework moniker of this build.</summary>
#if NET11_0_OR_GREATER
    public static string Framework => "net11.0";
#elif NET10_0_OR_GREATER
    public static string Framework => "net10.0";
#else
    public static string Framework => "netstandard2.0";
#endif
}
