// The slice label layout's measurement caches: at most their capacity, and when full the entry used longest ago goes.

using Filee.App.Controls;

namespace Filee.App.Tests;

public class LruCacheTests
{
    // A, B and C added in that order: A is the least recently used.
    private static LruCache<string, int> Full()
    {
        var cache = new LruCache<string, int>(3);
        cache.Add("A", 1);
        cache.Add("B", 2);
        cache.Add("C", 3);
        return cache;
    }

    private static void AssertHolds(LruCache<string, int> cache, params (string Key, int Value)[] expected)
    {
        Assert.Equal(expected.Length, cache.Count);
        foreach (var (key, value) in expected)
        {
            Assert.True(cache.TryGetValue(key, out var held), $"{key} was dropped");
            Assert.Equal(value, held);
        }
    }

    [Fact]
    public void A_full_cache_drops_only_the_entry_used_longest_ago()
    {
        var cache = Full();

        Assert.Equal(4, cache.Add("D", 4));

        Assert.False(cache.TryGetValue("A", out _));
        AssertHolds(cache, ("B", 2), ("C", 3), ("D", 4));

        // B, C and D were just looked up in that order, so B and then C go.
        cache.Add("E", 5);
        cache.Add("F", 6);
        Assert.False(cache.TryGetValue("B", out _));
        Assert.False(cache.TryGetValue("C", out _));
        AssertHolds(cache, ("D", 4), ("E", 5), ("F", 6));
    }

    [Fact]
    public void A_cache_of_one_keeps_only_the_last_entry()
    {
        var cache = new LruCache<string, int>(1);
        cache.Add("A", 1);
        cache.Add("B", 2);

        Assert.False(cache.TryGetValue("A", out _));
        AssertHolds(cache, ("B", 2));
    }

    [Fact]
    public void Looking_an_entry_up_keeps_it_over_older_ones()
    {
        var cache = Full();

        Assert.True(cache.TryGetValue("A", out _));
        cache.Add("D", 4);

        Assert.False(cache.TryGetValue("B", out _));
        AssertHolds(cache, ("A", 1), ("C", 3), ("D", 4));
    }

    [Fact]
    public void Adding_a_key_again_replaces_its_value_without_dropping_another()
    {
        var cache = Full();

        Assert.Equal(20, cache.Add("B", 20));
        Assert.Equal(3, cache.Count);

        // B is now the most recent, then C, then A, so D and E drop A and C.
        cache.Add("D", 4);
        cache.Add("E", 5);
        Assert.False(cache.TryGetValue("A", out _));
        Assert.False(cache.TryGetValue("C", out _));
        AssertHolds(cache, ("B", 20), ("D", 4), ("E", 5));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_cache_holds_at_least_one_entry(int capacity) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new LruCache<string, int>(capacity));
}
