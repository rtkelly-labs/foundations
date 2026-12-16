using MultiTarget;
using Xunit;

namespace MultiTarget.Tests;

public sealed class BuiltForTests
{
#if NET11_0_OR_GREATER
    private const string Expected = "net11.0";
#else
    private const string Expected = "net10.0";
#endif

    [Fact]
    public void The_library_build_matches_the_test_framework() => Assert.Equal(Expected, BuiltFor.Framework);
}
