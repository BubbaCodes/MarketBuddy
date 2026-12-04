using System;
using System.Collections.Concurrent;
using System.Net.Http;
using System.Net;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace MarketBuddy;

internal readonly record struct MarketKey(uint Item, uint World);
internal sealed record MarketResult(MarketPrices? Prices, string? Error, DateTimeOffset ExpiresAt);

internal sealed class MarketClient : IDisposable
{
    private readonly HttpClient http;
    private readonly ConcurrentDictionary<MarketKey, MarketResult> cache = new();
    private readonly Action<Exception> reportError;
    private CancellationTokenSource? active;
    private Task? activeTask;
    private (uint Item, uint Home, uint Current)? selection;
    private long retryAfterTicks;

    public MarketClient(Action<Exception> reportError, HttpMessageHandler? handler = null)
    {
        this.reportError = reportError;
        http = handler == null ? new HttpClient() : new HttpClient(handler);
        http.Timeout = TimeSpan.FromSeconds(15);
        http.DefaultRequestHeaders.UserAgent.ParseAdd("MarketBuddy/0.1.0");
    }

    public MarketResult? Get(uint item, uint world)
    {
        return cache.TryGetValue(new MarketKey(item, world), out var result) &&
               result.ExpiresAt > DateTimeOffset.UtcNow ? result : null;
    }

    public void Select(uint item, uint home, uint current)
    {
        var next = (item, home, current);
        if (selection == next && (activeTask is { IsCompleted: false } ||
                                  (Get(item, current) != null && Get(item, home) != null)))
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
            await FetchAsync(item, current, token).ConfigureAwait(false);
            if (home != current)
                await FetchAsync(item, home, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (ObjectDisposedException) when (token.IsCancellationRequested)
        {
        }
    }

    private async Task FetchAsync(uint item, uint world, CancellationToken token)
    {
        if (Get(item, world) != null)
            return;
        var key = new MarketKey(item, world);
        var retryAt = new DateTimeOffset(Interlocked.Read(ref retryAfterTicks), TimeSpan.Zero);
        if (retryAt > DateTimeOffset.UtcNow)
        {
            Store(key, new MarketResult(null, "Universalis rate limit; retrying later.", retryAt));
            return;
        }
        try
        {
            using var response = await http.GetAsync($"https://universalis.app/api/v2/aggregated/{world}/{item}", token)
                .ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                var now = DateTimeOffset.UtcNow;
                var retry = response.Headers.RetryAfter?.Date ??
                            now.Add(response.Headers.RetryAfter?.Delta ?? TimeSpan.FromMinutes(1));
                if (retry <= now)
                    retry = now.AddMinutes(1);
                Interlocked.Exchange(ref retryAfterTicks, retry.UtcTicks);
                reportError(new HttpRequestException($"Universalis rate limited requests until {retry:u}."));
                Store(key, new MarketResult(null, "Universalis rate limit; retrying later.", retry));
                return;
            }
            response.EnsureSuccessStatusCode();
            var json = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            var prices = MarketData.Parse(json, item, world);
            Store(key, new MarketResult(prices, null, DateTimeOffset.UtcNow.AddMinutes(5)));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException)
        {
            reportError(ex);
            Store(key, new MarketResult(null, "Universalis unavailable; retrying shortly.", DateTimeOffset.UtcNow.AddSeconds(30)));
        }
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
