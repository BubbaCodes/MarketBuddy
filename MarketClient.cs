using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Net;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace MarketBuddy;

internal enum MarketRegion { NorthAmerica, Europe }
internal readonly record struct MarketKey(uint Item, string Scope);
internal sealed record MarketResult(QualityPrices? Prices, string? Error, DateTimeOffset ExpiresAt);

internal sealed class MarketClient : IDisposable
{
    private readonly HttpClient http;
    private readonly ConcurrentDictionary<MarketKey, MarketResult> cache = new();
    private readonly Action<Exception> reportError;
    private readonly SemaphoreSlim requestGate = new(1, 1);
    private readonly TimeSpan requestInterval;
    private DateTimeOffset lastRequest = DateTimeOffset.MinValue;
    private CancellationTokenSource? active;
    private Task? activeTask;
    private (uint Item, uint Home, uint Current)? selection;
    private long retryAfterTicks;

    public MarketClient(Action<Exception> reportError, HttpMessageHandler? handler = null, TimeSpan? requestInterval = null)
    {
        this.reportError = reportError;
        this.requestInterval = requestInterval ?? TimeSpan.FromMilliseconds(250);
        http = handler == null ? new HttpClient() : new HttpClient(handler);
        http.Timeout = TimeSpan.FromSeconds(15);
        http.DefaultRequestHeaders.UserAgent.ParseAdd("MarketBuddy/0.1.3");
    }

    public MarketResult? Get(uint item, uint world) => GetScope(item, WorldScope(world));

    public MarketResult? GetRegion(uint item, MarketRegion region) => GetScope(item, RegionScope(region));

    private MarketResult? GetScope(uint item, string scope)
    {
        return cache.TryGetValue(new MarketKey(item, scope), out var result) &&
               result.ExpiresAt > DateTimeOffset.UtcNow ? result : null;
    }

    private static string WorldScope(uint world) => world.ToString(CultureInfo.InvariantCulture);

    private static string RegionScope(MarketRegion region) => region switch
    {
        MarketRegion.NorthAmerica => "North-America",
        MarketRegion.Europe => "Europe",
        _ => throw new ArgumentOutOfRangeException(nameof(region)),
    };

    public void Select(uint item, uint home, uint current)
    {
        var next = (item, home, current);
        if (selection == next && (activeTask is { IsCompleted: false } ||
                                  (Get(item, current) != null && Get(item, home) != null &&
                                   GetRegion(item, MarketRegion.NorthAmerica) != null &&
                                   GetRegion(item, MarketRegion.Europe) != null)))
            return;

        Stop();
        selection = next;
        var cancellation = new CancellationTokenSource();
        active = cancellation;
        activeTask = LoadAsync(item, home, current, cancellation.Token);
    }

    public void Stop()
    {
        selection = null;
        active?.Cancel();
        active?.Dispose();
        active = null;
        activeTask = null;
    }

    private async Task LoadAsync(uint item, uint home, uint current, CancellationToken token)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(400), token).ConfigureAwait(false);
            var details = new Dictionary<(uint World, bool Hq), (string? Json, string? Error)>();
            await FetchAsync(item, WorldScope(current), current, false, details, token).ConfigureAwait(false);
            if (home != current)
                await FetchAsync(item, WorldScope(home), home, false, details, token).ConfigureAwait(false);
            await FetchAsync(item, RegionScope(MarketRegion.NorthAmerica), 0, true, details, token).ConfigureAwait(false);
            await FetchAsync(item, RegionScope(MarketRegion.Europe), 0, true, details, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (ObjectDisposedException) when (token.IsCancellationRequested)
        {
        }
    }

    private async Task FetchAsync(uint item, string scope, uint world, bool region,
        Dictionary<(uint World, bool Hq), (string? Json, string? Error)> details, CancellationToken token)
    {
        if (GetScope(item, scope) != null)
            return;
        var key = new MarketKey(item, scope);
        try
        {
            var json = await GetJsonAsync($"https://universalis.app/api/v2/aggregated/{scope}/{item}", token)
                .ConfigureAwait(false);
            var prices = MarketData.Parse(json, item, world);
            var incomplete = false;

            async Task<Listing?> AddQuantity(Listing? listing)
            {
                if (listing == null)
                    return null;
                if (listing.WorldId == 0)
                {
                    incomplete = true;
                    return listing with { QuantityError = "world unknown" };
                }
                var detailKey = (listing.WorldId, listing.HighQuality);
                if (!details.TryGetValue(detailKey, out var detail))
                {
                    try
                    {
                        var quality = listing.HighQuality ? "true" : "false";
                        var url = $"https://universalis.app/api/v2/{listing.WorldId}/{item}?listings=1&entries=0&hq={quality}&fields=itemID,worldID,lastUploadTime,listings.pricePerUnit,listings.quantity,listings.hq";
                        detail = (await GetJsonAsync(url, token).ConfigureAwait(false), null);
                    }
                    catch (RateLimitException)
                    {
                        detail = (null, "rate limited");
                    }
                    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !token.IsCancellationRequested)
                    {
                        reportError(ex);
                        detail = (null, "lookup failed");
                    }
                    details.Add(detailKey, detail);
                }
                if (detail.Error != null)
                {
                    incomplete = true;
                    return listing with { QuantityError = detail.Error };
                }
                try
                {
                    var enriched = MarketData.WithQuantity(detail.Json!, item, listing);
                    incomplete |= enriched.Quantity == null;
                    return enriched;
                }
                catch (JsonException ex)
                {
                    reportError(ex);
                    incomplete = true;
                    return listing with { QuantityError = "invalid data" };
                }
            }

            var selected = region ? prices.Region : prices.World;
            var enriched = new QualityPrices(await AddQuantity(selected.Nq).ConfigureAwait(false),
                await AddQuantity(selected.Hq).ConfigureAwait(false));
            Store(key, new MarketResult(enriched, null,
                DateTimeOffset.UtcNow.Add(incomplete ? TimeSpan.FromSeconds(30) : TimeSpan.FromMinutes(5))));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (RateLimitException ex)
        {
            Store(key, new MarketResult(null, "Universalis rate limit; retrying later.", ex.RetryAt));
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException)
        {
            reportError(ex);
            Store(key, new MarketResult(null, "Universalis unavailable; retrying shortly.", DateTimeOffset.UtcNow.AddSeconds(30)));
        }
    }

    private async Task<string> GetJsonAsync(string url, CancellationToken token)
    {
        await requestGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var retryAt = new DateTimeOffset(Interlocked.Read(ref retryAfterTicks), TimeSpan.Zero);
            if (retryAt > DateTimeOffset.UtcNow)
                throw new RateLimitException(retryAt);
            var wait = lastRequest + requestInterval - DateTimeOffset.UtcNow;
            if (wait > TimeSpan.Zero)
                await Task.Delay(wait, token).ConfigureAwait(false);
            lastRequest = DateTimeOffset.UtcNow;
            using var response = await http.GetAsync(url, token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                var now = DateTimeOffset.UtcNow;
                var retry = response.Headers.RetryAfter?.Date ??
                            now.Add(response.Headers.RetryAfter?.Delta ?? TimeSpan.FromMinutes(1));
                if (retry <= now)
                    retry = now.AddMinutes(1);
                Interlocked.Exchange(ref retryAfterTicks, retry.UtcTicks);
                reportError(new HttpRequestException($"Universalis rate limited requests until {retry:u}."));
                throw new RateLimitException(retry);
            }
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        }
        finally
        {
            requestGate.Release();
        }
    }

    private sealed class RateLimitException(DateTimeOffset retryAt) : Exception
    {
        public DateTimeOffset RetryAt { get; } = retryAt;
    }

    private void Store(MarketKey key, MarketResult result)
    {
        if (cache.Count >= 256)
            cache.Clear();
        cache[key] = result;
    }

    public void Dispose()
    {
        Stop();
        http.Dispose();
    }
}
