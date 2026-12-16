using SwitchVisualMap.Services;

namespace SwitchVisualMap.Tests;

public class NaturalComparerTests
{
    [Fact]
    public void Orders_numbers_numerically_and_prefixes_alphabetically()
    {
        var names = new[] { "Gi1/0/10", "Gi1/0/2", "Fa0/1", "Gi1/0/1", "Gi2/0/1", "Te1/0/1" };
        var sorted = names.OrderBy(n => n, NaturalComparer.Instance).ToArray();
        Assert.Equal(new[] { "Fa0/1", "Gi1/0/1", "Gi1/0/2", "Gi1/0/10", "Gi2/0/1", "Te1/0/1" }, sorted);
    }
}
