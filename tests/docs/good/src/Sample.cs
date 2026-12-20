namespace GoodSample;

/// <summary>
/// Evaluates a value without side effects.
/// See <c>docs/guide.md#guide</c> for design notes.
/// </summary>
/// <example>
/// <code>
/// Sample.Add(1, 2) ──▶ 3
/// Sample.Add(2, 3) ──▶ 5
/// Sample.Add(0, 0) ──▶ 0
/// Sample.Add(-1, 1) ──▶ 0
/// Sample.Add(10, 20) ──▶ 30
/// </code>
/// </example>
public static class Sample
{
    /// <summary>
    /// Usage:
    /// ```csharp
    /// Sample.Add(1, 2);
    /// Sample.Add(2, 3);
    /// Sample.Add(3, 4);
    /// ```
    /// See docs/guide.md#guide.
    /// </summary>
    public static int Add(int a, int b)
    {
        // Line one of a narrow inline comment.
        // Line two stays within the budget.
        // Line three is still allowed.
        // ```csharp
        // var one = 1;
        // var two = 2;
        // var three = 3;
        // var four = 4;
        // var five = 5;
        // ```
        const string raw = """
            // docs/missing.md
            // ======== not a banner ========
            """;
        const string verbatim = @"
            // docs/missing.md
            /// <summary>TODO not a real summary</summary>
            ";
        return a + b + raw.Length + verbatim.Length; // docs/guide.md#setup
    }

    /* See docs/guide.md#caf%C3%A9 for the café section. */
    /// <summary>Returns <paramref name="value"/> unchanged.</summary>
    public static int Identity(int value) => value; // docs/guide.md#topic-2
}
