namespace SilentCatchValid;

internal sealed record StepOutcome(bool Succeeded, string? Error);

internal static class ValidCatches
{
    internal static void Rethrow(Action work, Action cleanup)
    {
        try
        {
            work();
        }
        catch (IOException)
        {
            cleanup();
            throw;
        }
    }

    internal static string WrapAndRethrow(Func<string> work)
    {
        try
        {
            return work();
        }
        catch (IOException ex)
        {
            throw new InvalidOperationException("Failed to read input.", ex);
        }
    }

    internal static string? LogAndFallback(Func<string> work, Action<Exception> log)
    {
        try
        {
            return work();
        }
        catch (FormatException ex)
        {
            log(ex);
            return null;
        }
    }

    internal static StepOutcome TypedError(Action work)
    {
        try
        {
            work();
            return new StepOutcome(true, null);
        }
        catch (IOException ex)
        {
            return new StepOutcome(false, ex.Message);
        }
    }

    internal static void SuppressedBestEffortCleanup(Action cleanup)
    {
        try
        {
            cleanup();
        }
#pragma warning disable FND001 // best-effort temp cleanup where failure is non-actionable
        catch (IOException)
        {
        }
#pragma warning restore FND001
    }
}
