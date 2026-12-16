namespace Veltrix.Tests.State;

using Veltrix.Core.Models;
using Xunit;

public sealed class ProductDataTests
{
    [Fact]
    public void AdoptsThePreviousStoreAndKeepsAnExistingVeltrixStore()
    {
        var local = Path.Combine(Path.GetTempPath(), "Veltrix-path-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var current = Path.Combine(local, "Veltrix");
            var previous = Path.Combine(local, "AdaptiveComputing");
            Assert.Equal(current, ProductData.ResolveDirectory(local));
            Directory.CreateDirectory(previous);
            File.WriteAllText(Path.Combine(previous, "window.json"), "{}");
            Assert.Equal(previous, ProductData.ResolveDirectory(local));
            Assert.False(Directory.Exists(current));
            Directory.CreateDirectory(current);
            Assert.Equal(current, ProductData.ResolveDirectory(local));
            Assert.True(File.Exists(Path.Combine(previous, "window.json")));
        }
        finally { if (Directory.Exists(local)) Directory.Delete(local, recursive: true); }
    }
}
