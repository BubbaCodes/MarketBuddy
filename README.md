# Market Buddy

![Market Buddy plugin icon](icon.png)

Market Buddy is a Dalamud plugin that shows Universalis market-board prices beside the game's item tooltip.

> **Early release:** it has not been tested in a live game client yet.

## Install in-game

1. In game, enter `/xlsettings` and open the **Experimental** tab.
2. Under **Custom Plugin Repositories**, paste this URL into an empty row:
   `https://raw.githubusercontent.com/BubbaCodes/MarketBuddy/main/repo.json`
3. Click **+**, enable the repository, then click **Save and Close**.
4. Enter `/xlplugins`, search for **Market Buddy**, and click **Install**.
5. Hover over a marketable item to see its prices next to the item tooltip.

Enter `/marketbuddy` to toggle the price panel on or off. The choice is saved.

## Reading the prices

- **Home**: the cheapest listing on your character's home world.
- **Current**: the cheapest listing on the world you are currently visiting or playing on.
- **Data center**: the cheapest listing across the current world's data center.
- **Region**: the cheapest listing across all data centers in the current world's region.

Each line shows the lowest reported **price per item** across normal-quality and high-quality listings, labels it NQ or HQ, and names the world. The age is the time since Universalis last received market data for that world; **age unknown** means it did not provide a timestamp. Tied prices prefer NQ.

If you're traveling, Home remains your home world, while Current, Data center and Region follow your current world. Regional results may be on another data center or a world you cannot currently visit. The plugin does not travel, purchase items, or account for purchase tax or stack sizes.

## Data and privacy

Prices are community-reported estimates from [Universalis](https://universalis.app/), not live guarantees. Listings may be stale, sold, incomplete, or unavailable even when a price is shown. Check the market board before buying. **No listing reported** means Universalis did not return a minimum, not that no listing exists.

Market Buddy sends the hovered item ID and relevant world IDs to Universalis; it does not send character names or account information. Like other websites, Universalis can see your IP address. Lookups wait for a brief hover, use a five-minute local cache, and back off on errors or rate limits. Untradeable items and items that cannot be listed on the market board are skipped.

## Developing

Install the Dalamud development assemblies, then run:

```powershell
dotnet build MarketBuddy.csproj -c Release
dotnet test MarketBuddy.Tests\MarketBuddy.Tests.csproj -c Release
```

In the plugin installer, development plugins use the DLL at `bin\Release\MarketBuddy.dll`, not the ZIP in the `MarketBuddy` subfolder.
