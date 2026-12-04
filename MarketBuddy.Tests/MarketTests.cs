using System;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MarketBuddy;
using Xunit;

public class MarketTests
{
    private const string Data = """
        {"results":[{"itemId":42,
        "nq":{"minListing":{"world":{"price":100},"dc":{"price":60,"worldId":79},"region":{"price":50,"worldId":408}}},
        "hq":{"minListing":{"world":{"price":90},"dc":{"price":80,"worldId":73},"region":{"price":20,"worldId":77}}},
        "worldUploadTimes":[{"worldId":73,"timestamp":1700000000000},{"worldId":79,"timestamp":1700000100000},{"worldId":77,"timestamp":1700000200000}]}],"failedItems":[]}
        """;

    [Fact]
    public void ChoosesCheapestQualityIndependentlyForEveryScopeAndUsesWinningWorldAge()
    {
        var result = MarketData.Parse(Data, 42, 73);
        Assert.Equal(90, result.World!.Price);
        Assert.True(result.World.HighQuality);
        Assert.Equal(73u, result.World.WorldId);
        Assert.Equal(60, result.DataCenter!.Price);
        Assert.False(result.DataCenter.HighQuality);
        Assert.Equal(79u, result.DataCenter.WorldId);
        Assert.Equal(20, result.Region!.Price);
        Assert.Equal(77u, result.Region.WorldId);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1700000200000), result.Region.UpdatedAt);
    }

    [Fact]
    public void EmptyAndMissingTimestampAreNotTreatedAsFreeOrFresh()
    {
        var json = """{"results":[{"itemId":42,"nq":{"minListing":{"world":{"price":0},"region":{"price":1,"worldId":77}}},"hq":{"minListing":{}}}]}""";
        var result = MarketData.Parse(json, 42, 73);
        Assert.Null(result.World);
        Assert.Null(result.DataCenter);
        Assert.Null(result.Region!.UpdatedAt);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"results\":[]}")]
    [InlineData("{\"results\":[{\"itemId\":42}]}")]
    [InlineData("{\"results\":[{\"itemId\":42,\"nq\":{\"minListing\":{\"world\":{\"price\":\"bad\"}}},\"hq\":{}}]}")]
    public void InvalidOrFailedResponsesAreErrors(string json) =>
        Assert.Throws<JsonException>(() => MarketData.Parse(json, 42, 73));

    [Fact]
    public async Task FetchesCurrentAndHomeSeparatelyAndReusesCache()
    {
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Data) });
        using var client = new MarketClient(ex => throw ex, handler);
        client.Select(42, 79, 73);
        await WaitUntil(() => client.Get(42, 73) != null && client.Get(42, 79) != null);
        Assert.Equal(73u, client.Get(42, 73)!.Prices!.World!.WorldId);
        Assert.Equal(79u, client.Get(42, 79)!.Prices!.World!.WorldId);
        client.Stop();
        client.Select(42, 79, 73);
        await Task.Delay(600);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task RateLimitPreventsRequestsForOtherItems()
    {
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.TooManyRequests));
        using var client = new MarketClient(_ => { }, handler);
        client.Select(42, 73, 73);
        await WaitUntil(() => client.Get(42, 73) != null);
        client.Select(43, 73, 73);
        await WaitUntil(() => client.Get(43, 73) != null);
        Assert.Single(handler.Requests);
        Assert.Contains("rate limit", client.Get(43, 73)!.Error);
    }

    [Fact]
    public async Task BriefHoverDoesNotIssueRequest()
    {
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Data) });
        using var client = new MarketClient(ex => throw ex, handler);
        client.Select(42, 73, 73);
        client.Stop();
        await Task.Delay(600);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task HttpFailureIsVisibleAndDoesNotTriggerRepeatedRequests()
    {
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        var errors = new ConcurrentQueue<Exception>();
        using var client = new MarketClient(errors.Enqueue, handler);
        client.Select(42, 73, 73);
        await WaitUntil(() => client.Get(42, 73) != null);
        Assert.NotNull(client.Get(42, 73)!.Error);
        Assert.Single(errors);
        client.Stop();
        client.Select(42, 73, 73);
        await Task.Delay(600);
        Assert.Single(handler.Requests);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++)
            await Task.Delay(20);
        Assert.True(condition());
    }

    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> response) : HttpMessageHandler
    {
        public ConcurrentQueue<Uri?> Requests { get; } = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Enqueue(request.RequestUri);
            return Task.FromResult(response(request));
        }
    }
}
