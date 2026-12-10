using [[ library_name ]];
using Xunit;

namespace [[ library_name ]].Tests;

public sealed class GreeterTests
{
    [Fact]
    public void Greet_formats_a_greeting_for_a_non_empty_name()
    {
        // Arrange
        const string name = "world";

        // Act
        var actual = Greeter.Greet(name);

        // Assert
        Assert.True(actual == "Hello, world!", "Greeter.Greet must include the supplied name in the formatted greeting.");
    }
}
