namespace MutationProbe.Pricing;

/// <summary>A price rule whose boundary the tests check, so every mutant in it dies.</summary>
public static class Discount
{
    /// <summary>Whether an order of <paramref name="total"/> earns the discount.</summary>
    /// <param name="total">The order's total.</param>
    /// <returns>True from 100 up.</returns>
    public static bool Applies(int total) => total >= 100;
}
