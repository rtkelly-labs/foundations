namespace MutationProbe;

/// <summary>Fully covered in part and never checked, which line coverage cannot tell from <see cref="Pricing.Discount"/>.</summary>
public static class Shipping
{
    /// <summary>The fee for <paramref name="weight"/>. A test calls it and ignores the answer.</summary>
    /// <param name="weight">The parcel's weight.</param>
    /// <returns>The fee.</returns>
    public static int Fee(int weight) => weight + 5;

    /// <summary>The fee for two parcels. No test calls it.</summary>
    /// <param name="first">The first parcel's weight.</param>
    /// <param name="second">The second parcel's weight.</param>
    /// <returns>The fee.</returns>
    public static int Combined(int first, int second) => first * second;
}
