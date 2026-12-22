using MutationProbe.Pricing;
using Xunit;

namespace MutationProbe.Tests;

public sealed class ProbeTests
{
    [Theory]
    [InlineData(99, false)]
    [InlineData(100, true)]
    public void The_discount_starts_at_100(int total, bool applies) => Assert.Equal(applies, Discount.Applies(total));

    // Weak on purpose: it runs Fee and checks nothing about it.
    [Fact]
    public void A_fee_is_worked_out() => _ = Shipping.Fee(3);
}
