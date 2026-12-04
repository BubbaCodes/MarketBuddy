using System;
using System.Collections.Generic;
using System.Text.Json;

namespace MarketBuddy;

internal sealed record Listing(long Price, bool HighQuality, uint WorldId, DateTimeOffset? UpdatedAt);
internal sealed record MarketPrices(Listing? World, Listing? DataCenter, Listing? Region);

internal static class MarketData
{
    public static MarketPrices Parse(string json, uint itemId, uint worldId)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
            throw new JsonException("Universalis response does not contain results.");

        JsonElement? result = null;
        foreach (var item in results.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("itemId", out var id) &&
                id.ValueKind == JsonValueKind.Number && id.TryGetUInt32(out var value) && value == itemId)
            {
                result = item;
                break;
            }
        }
        if (result == null)
            throw new JsonException($"Universalis returned no result for item {itemId}.");
        if (!result.Value.TryGetProperty("nq", out _) || !result.Value.TryGetProperty("hq", out _))
            throw new JsonException("Universalis returned incomplete quality data.");

        var timestamps = new Dictionary<uint, DateTimeOffset>();
        if (result.Value.TryGetProperty("worldUploadTimes", out var uploads) && uploads.ValueKind == JsonValueKind.Array)
        {
            foreach (var upload in uploads.EnumerateArray())
            {
                if (upload.ValueKind == JsonValueKind.Object &&
                    upload.TryGetProperty("worldId", out var id) && id.ValueKind == JsonValueKind.Number &&
                    id.TryGetUInt32(out var idValue) && upload.TryGetProperty("timestamp", out var time) &&
                    time.ValueKind == JsonValueKind.Number && time.TryGetInt64(out var milliseconds))
                {
                    try { timestamps[idValue] = DateTimeOffset.FromUnixTimeMilliseconds(milliseconds); }
                    catch (ArgumentOutOfRangeException) { throw new JsonException("Universalis returned an invalid upload timestamp."); }
                }
            }
        }

        return new MarketPrices(
            Cheapest(result.Value, "world", worldId, timestamps),
            Cheapest(result.Value, "dc", worldId, timestamps),
            Cheapest(result.Value, "region", worldId, timestamps));
    }

    private static Listing? Cheapest(JsonElement item, string scope, uint currentWorld,
        Dictionary<uint, DateTimeOffset> timestamps)
    {
        var nq = ReadListing(item, "nq", scope, currentWorld, timestamps);
        var hq = ReadListing(item, "hq", scope, currentWorld, timestamps);
        return nq == null ? hq : hq == null || nq.Price <= hq.Price ? nq : hq;
    }

    private static Listing? ReadListing(JsonElement item, string quality, string scope, uint currentWorld,
        Dictionary<uint, DateTimeOffset> timestamps)
    {
        if (!item.TryGetProperty(quality, out var group) || group.ValueKind == JsonValueKind.Null)
            return null;
        if (group.ValueKind != JsonValueKind.Object)
            throw new JsonException("Universalis returned invalid quality data.");
        if (!group.TryGetProperty("minListing", out var minimum) || minimum.ValueKind == JsonValueKind.Null)
            return null;
        if (minimum.ValueKind != JsonValueKind.Object)
            throw new JsonException("Universalis returned invalid listing data.");
        if (!minimum.TryGetProperty(scope, out var listing) || listing.ValueKind == JsonValueKind.Null)
            return null;
        if (listing.ValueKind != JsonValueKind.Object ||
            !listing.TryGetProperty("price", out var price) || price.ValueKind != JsonValueKind.Number ||
            !price.TryGetInt64(out var value))
            throw new JsonException("Universalis returned an invalid listing price.");
        if (value <= 0)
            return null;

        var world = scope == "world" ? currentWorld : 0;
        if (listing.TryGetProperty("worldId", out var listedWorld) &&
            listedWorld.ValueKind == JsonValueKind.Number && listedWorld.TryGetUInt32(out var id))
            world = id;
        DateTimeOffset? updated = timestamps.TryGetValue(world, out var time) ? time : null;
        return new Listing(value, quality == "hq", world, updated);
    }
}
