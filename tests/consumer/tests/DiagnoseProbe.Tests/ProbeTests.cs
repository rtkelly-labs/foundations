using Xunit;

namespace DiagnoseProbe.Tests;

public sealed class ProbeTests
{
    [Fact]
    public void A_steady_test() => Assert.Equal(TimeSpan.FromHours(5.5), TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata").BaseUtcOffset);

    // Its row is named "0,5" in some locales, which is not a change of result.
    [Theory]
    [InlineData(0.5)]
    public void A_steady_test_with_a_name_that_varies(double value) => Assert.True(value < 1);

    // Wrong on purpose: true on a build machine set to UTC and false on a developer's laptop.
    [Fact]
    public void A_test_that_assumes_UTC() => Assert.Equal(TimeSpan.Zero, TimeZoneInfo.Local.BaseUtcOffset);
}
