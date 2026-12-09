namespace [[ project_name ]];

/// <summary>
/// Starter entry point. Replace with your domain types.
/// </summary>
[% if dotnet_archetype == 'cli' %]internal[% else %]public[% endif %] static class Greeter
{
    /// <summary>
    /// Formats a greeting for the given name.
    /// </summary>
    public static string Greet(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return $"Hello, {name}!";
    }
}
