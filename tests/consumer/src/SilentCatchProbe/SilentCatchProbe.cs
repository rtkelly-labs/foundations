using System.Text.Json;

namespace SilentCatchProbe;

internal static class Probe
{
    internal static void EmptyTyped(Action work)
    {
        try
        {
            work();
        }
        catch (IOException)
        {
        }
    }

    internal static string? SwallowToNull(Func<string> work)
    {
        try
        {
            return work();
        }
        catch (FormatException)
        {
            return null;
        }
    }

    internal static int[] SwallowToEmpty(Func<int[]> work)
    {
        try
        {
            return work();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    internal static bool FilterOnlyReference(Func<bool> work)
    {
        try
        {
            return work();
        }
        catch (InvalidOperationException ex) when (ex.Message.Length > 0)
        {
            return false;
        }
    }
}
