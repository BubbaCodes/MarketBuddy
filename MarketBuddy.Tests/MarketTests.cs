using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MarketBuddy;
using Xunit;

public class MarketTests
{
    [Fact]
    public void WrapsPriceTextWithinTheAvailableWidth()
    {
        var result = TooltipLayout.Wrap("Home: World\n  NQ: 100 gil | stack 7", 13, value => value.Length);
        Assert.Equal("Home: World\n  NQ: 100 gil\n  | stack 7", result);
        Assert.Null(TooltipLayout.Wrap("  too-long-for-width", 8, value => value.Length));
    }

    [Fact]
    public void KeepsExpandedTooltipOnScreenOrReportsThatItCannotFit()
    {
        Assert.Equal((short)300, TooltipLayout.FitY(300, 200, 600));
        Assert.Equal((short)400, TooltipLayout.FitY(500, 200, 600));
        Assert.Null(TooltipLayout.FitY(0, 601, 600));
        Assert.Null(TooltipLayout.FitY(0, 10, 0));
    }

    private const string Data = """
        {"results":[{"itemId":42,
        "nq":{"minListing":{"world":{"price":100},"dc":{"price":60,"worldId":79},"region":{"price":50,"worldId":408}}},
        "hq":{"minListing":{"world":{"price":90},"dc":{"price":80,"worldId":79},"region":{"price":20,"worldId":77}}},
        "worldUploadTimes":[{"worldId":73,"timestamp":1700000000000},{"worldId":79,"timestamp":1700000100000},{"worldId":77,"timestamp":1700000200000}]}],"failedItems":[]}
        """;
    private const string NorthAmericaData = """
        {"results":[{"itemId":42,
        "nq":{"minListing":{"region":{"price":60,"worldId":79}}},
        "hq":{"minListing":{"region":{"price":90,"worldId":73}}},
        "worldUploadTimes":[{"worldId":79,"timestamp":1700000100000},{"worldId":73,"timestamp":1700000000000}]}]}
        """;
    private const string EuropeData = """
        {"results":[{"itemId":42,
        "nq":{"minListing":{"region":{"price":50,"worldId":408}}},
        "hq":{"minListing":{"region":{"price":20,"worldId":77}}},
        "worldUploadTimes":[{"worldId":408,"timestamp":1700000300000},{"worldId":77,"timestamp":1700000200000}]}]}
        """;

    [Fact]
    public void PreservesBothQualitiesForEveryScopeAndUsesWinningWorldAge()
    {
        var result = MarketData.Parse(Data, 42, 73);
        Assert.Equal(100, result.World.Nq!.Price);
        Assert.Equal(90, result.World.Hq!.Price);
        Assert.True(result.World.Hq.HighQuality);
        Assert.Equal(73u, result.World.Hq.WorldId);
        Assert.Equal(60, result.DataCenter.Nq!.Price);
        Assert.False(result.DataCenter.Nq.HighQuality);
        Assert.Equal(79u, result.DataCenter.Nq.WorldId);
        Assert.Equal(50, result.Region.Nq!.Price);
        Assert.Equal(20, result.Region.Hq!.Price);
        Assert.Equal(77u, result.Region.Hq.WorldId);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1700000200000), result.Region.Hq.UpdatedAt);
    }

    [Fact]
    public void EmptyAndMissingTimestampAreNotTreatedAsFreeOrFresh()
    {
        var json = """{"results":[{"itemId":42,"nq":{"minListing":{"world":{"price":0},"region":{"price":1,"worldId":77}}},"hq":{"minListing":{}}}]}""";
        var result = MarketData.Parse(json, 42, 73);
        Assert.Null(result.World.Nq);
        Assert.Null(result.DataCenter.Nq);
        Assert.Null(result.Region.Nq!.UpdatedAt);
    }

    [Fact]
    public void DetailsAreMatchedToPriceQualityAndWorld()
    {
        var quote = new Listing(100, false, 73, null);
        var json = """{"itemID":42,"worldID":73,"lastUploadTime":1700000000000,"listings":[{"pricePerUnit":100,"quantity":7,"hq":false}]}""";
        var actual = MarketData.WithQuantity(json, 42, quote);
        Assert.Equal(7, actual.Quantity);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1700000000000), actual.UpdatedAt);
        var changed = MarketData.WithQuantity(json.Replace("\"pricePerUnit\":100", "\"pricePerUnit\":101"), 42, quote);
        Assert.Null(changed.Quantity);
        Assert.Equal("listing changed", changed.QuantityError);
        Assert.Throws<JsonException>(() => MarketData.WithQuantity(json.Replace("\"worldID\":73", "\"worldID\":79"), 42, quote));
        Assert.Throws<JsonException>(() => MarketData.WithQuantity(json.Replace("\"hq\":false", "\"hq\":true"), 42, quote));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"results\":[]}")]
    [InlineData("{\"results\":[{\"itemId\":42}]}")]
    [InlineData("{\"results\":[{\"itemId\":42,\"nq\":{\"minListing\":{\"world\":{\"price\":\"bad\"}}},\"hq\":{}}]}")]
    public void InvalidOrFailedResponsesAreErrors(string json) =>
        Assert.Throws<JsonException>(() => MarketData.Parse(json, 42, 73));

    [Fact]
    public async Task FetchesWorldsAndBothRegionsIndependentlyAndReusesCache()
    {
        var handler = new FakeHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.Contains("/aggregated/"))
            {
                var scope = request.RequestUri.Segments[^2].TrimEnd('/');
                var data = scope switch
                {
                    "North-America" => NorthAmericaData,
                    "Europe" => EuropeData,
                    "79" => Data.Replace("\"world\":{\"price\":100}", "\"world\":{\"price\":60}")
                        .Replace("\"world\":{\"price\":90}", "\"world\":{\"price\":80}"),
                    _ => Data,
                };
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(data) };
            }
            var world = request.RequestUri.Segments[^2].TrimEnd('/');
            var hq = request.RequestUri.Query.Contains("hq=true");
            var price = world switch { "73" => hq ? 90 : 100, "79" => hq ? 80 : 60, "77" => 20, _ => 50 };
            var json = $$"""{"itemID":42,"worldID":{{world}},"lastUploadTime":1700000000000,"listings":[{"pricePerUnit":{{price}},"quantity":7,"hq":{{hq.ToString().ToLowerInvariant()}}}]}""";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) };
        });
        using var client = new MarketClient(ex => throw ex, handler, TimeSpan.Zero);
        client.Select(42, 79, 73);
        await WaitUntil(() => client.Get(42, 73) != null && client.Get(42, 79) != null &&
                              client.GetRegion(42, MarketRegion.NorthAmerica) != null &&
                              client.GetRegion(42, MarketRegion.Europe) != null);
        Assert.Equal(100, client.Get(42, 73)!.Prices!.Nq!.Price);
        Assert.Equal(90, client.Get(42, 73)!.Prices!.Hq!.Price);
        Assert.Equal(7, client.Get(42, 73)!.Prices!.Nq!.Quantity);
        Assert.Equal(79u, client.Get(42, 79)!.Prices!.Nq!.WorldId);
        Assert.Equal(60, client.Get(42, 79)!.Prices!.Nq!.Price);
        var na = client.GetRegion(42, MarketRegion.NorthAmerica)!.Prices!;
        var eu = client.GetRegion(42, MarketRegion.Europe)!.Prices!;
        Assert.Equal((60L, 79u, 7), (na.Nq!.Price, na.Nq.WorldId, na.Nq.Quantity));
        Assert.Equal((90L, 73u, 7), (na.Hq!.Price, na.Hq.WorldId, na.Hq.Quantity));
        Assert.Equal((50L, 408u, 7), (eu.Nq!.Price, eu.Nq.WorldId, eu.Nq.Quantity));
        Assert.Equal((20L, 77u, 7), (eu.Hq!.Price, eu.Hq.WorldId, eu.Hq.Quantity));
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1700000000000), eu.Hq.UpdatedAt);
        Assert.Equal(10, handler.Requests.Count);
        var count = handler.Requests.Count;
        client.Stop();
        client.Select(42, 73, 79);
        await Task.Delay(600);
        Assert.Equal(count, handler.Requests.Count);
        client.Select(42, 73, 408);
        await WaitUntil(() => client.Get(42, 408) != null);
        Assert.Equal(408u, client.Get(42, 408)!.Prices!.Nq!.WorldId);
        Assert.Equal(1, handler.Requests.Count(uri => uri!.AbsolutePath.Contains("/aggregated/North-America/")));
        Assert.Equal(1, handler.Requests.Count(uri => uri!.AbsolutePath.Contains("/aggregated/Europe/")));
    }

    [Fact]
    public async Task EuropeFailureDoesNotHideWorldOrNorthAmericanPrices()
    {
        var handler = new FakeHandler(request =>
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath.Contains("/aggregated/Europe/"))
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            if (uri.AbsolutePath.Contains("/aggregated/"))
            {
                var json = uri.AbsolutePath.Contains("/aggregated/North-America/") ? NorthAmericaData : Data;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) };
            }
            var world = uri.Segments[^2].TrimEnd('/');
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($$"""{"itemID":42,"worldID":{{world}},"listings":[]}"""),
            };
        });
        var errors = new ConcurrentQueue<Exception>();
        using var client = new MarketClient(errors.Enqueue, handler, TimeSpan.Zero);
        client.Select(42, 73, 73);
        await WaitUntil(() => client.GetRegion(42, MarketRegion.Europe) != null);
        Assert.Equal(100, client.Get(42, 73)!.Prices!.Nq!.Price);
        Assert.Equal(60, client.GetRegion(42, MarketRegion.NorthAmerica)!.Prices!.Nq!.Price);
        Assert.NotNull(client.GetRegion(42, MarketRegion.Europe)!.Error);
        Assert.Single(errors);
    }

    [Fact]
    public async Task RateLimitPreventsRequestsForOtherItems()
    {
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.TooManyRequests));
        using var client = new MarketClient(_ => { }, handler);
        client.Select(42, 73, 73);
        await WaitUntil(() => client.GetRegion(42, MarketRegion.Europe) != null);
        client.Select(43, 73, 73);
        await WaitUntil(() => client.GetRegion(43, MarketRegion.Europe) != null);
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
        await WaitUntil(() => client.GetRegion(42, MarketRegion.Europe) != null);
        Assert.NotNull(client.Get(42, 73)!.Error);
        Assert.Equal(3, errors.Count);
        client.Stop();
        client.Select(42, 73, 73);
        await Task.Delay(600);
        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public async Task FailedDetailsKeepPricesAndReportUnavailableQuantity()
    {
        var errors = new ConcurrentQueue<Exception>();
        var handler = new FakeHandler(request => request.RequestUri!.AbsolutePath.Contains("/aggregated/")
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Data) }
            : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        using var client = new MarketClient(errors.Enqueue, handler, TimeSpan.Zero);
        client.Select(42, 73, 73);
        await WaitUntil(() => client.GetRegion(42, MarketRegion.Europe) != null);
        var quote = client.GetRegion(42, MarketRegion.Europe)!.Prices!.Hq!;
        Assert.Equal(20, quote.Price);
        Assert.Null(quote.Quantity);
        Assert.Equal("lookup failed", quote.QuantityError);
        Assert.NotEmpty(errors);
    }

    [Fact]
    public async Task RateLimitedDetailStopsFurtherRequestsButKeepsPrices()
    {
        var handler = new FakeHandler(request => request.RequestUri!.AbsolutePath.Contains("/aggregated/")
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Data) }
            : new HttpResponseMessage(HttpStatusCode.TooManyRequests));
        using var client = new MarketClient(_ => { }, handler, TimeSpan.Zero);
        client.Select(42, 73, 73);
        await WaitUntil(() => client.GetRegion(42, MarketRegion.Europe) != null);
        Assert.Equal(2, handler.Requests.Count);
        var result = client.Get(42, 73)!.Prices!;
        Assert.Equal(100, result.Nq!.Price);
        Assert.Equal("rate limited", result.Hq!.QuantityError);
        Assert.Contains("rate limit", client.GetRegion(42, MarketRegion.Europe)!.Error);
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
