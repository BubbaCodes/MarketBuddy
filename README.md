# Marketboard Tooltip

![Marketboard Tooltip plugin icon](icon.png)

Marketboard Tooltip is a Dalamud plugin that shows Universalis market-board prices inside the game's item tooltip.

> **Early release:** it has not been tested in a live game client yet.

## Install in-game

1. In game, enter `/xlsettings` and open the **Experimental** tab.
2. Under **Custom Plugin Repositories**, paste this URL into an empty row:
   `https://raw.githubusercontent.com/BubbaCodes/MarketBuddy/main/repo.json`
3. Click **+**, enable the repository, then click **Save and Close**.
4. Enter `/xlplugins`, search for **Marketboard Tooltip**, and click **Install**.
5. Hover over a marketable item to see its prices at the bottom of the item tooltip.

If you installed an earlier version, install Marketboard Tooltip again after updating the repository. Its new internal name avoids a Windows folder conflict with the separate Marketbuddy plugin. Dalamud treats it as a new plugin, so its enabled state and settings may need to be set again.

If the expanded tooltip or its text cannot fit, or the game tooltip layout is unavailable, prices appear in a separate panel beside it instead.

Enter `/marketbuddy` to toggle the price panel on or off. The existing command is retained from the plugin's previous name, Market Buddy. The choice is saved.

## Reading the prices

- **Home**: the cheapest listing on your character's home world.
- **Current**: the cheapest listing on the world you are currently visiting or playing on.
- **Cheapest: North America**: the cheapest listing across North American worlds.
- **Cheapest: Europe**: the cheapest listing across European worlds.

Each location has separate **NQ** and **HQ** lines showing the lowest reported **price per item**, the stack size of one cheapest listing, its world, and when that world's market data was last updated. **Age unknown** means Universalis did not provide an update time. If multiple listings have the same lowest price, the stack shown is one of those listings, not their combined quantity.

The price summary and listing details can update at different times. If the cheapest listing changes between requests, the stack is shown as unknown rather than being attached to the wrong price. Failed or rate-limited stack lookups are also marked as unknown and retried.

If you're traveling, Home remains your home world and Current follows the world you're on. Both regional comparisons are shown regardless of your current location. Regional results may be on a world you cannot currently visit. The plugin does not travel, purchase items, or include purchase tax.

## Data and privacy

Prices are community-reported estimates from [Universalis](https://universalis.app/), not live guarantees. Listings may be stale, sold, incomplete, or unavailable even when a price is shown. Check the market board before buying. **No listing reported** means Universalis did not return a minimum, not that no listing exists.

Marketboard Tooltip sends the hovered item ID and relevant world IDs to Universalis; it does not send character names or account information. Like other websites, Universalis can see your IP address. Lookups wait for a brief hover, use a five-minute local cache, and back off on errors or rate limits. Untradeable items and items that cannot be listed on the market board are skipped.

## Developing

Install the Dalamud development assemblies, then run:

```powershell
dotnet build MarketBuddy.csproj -c Release
dotnet test MarketBuddy.Tests\MarketBuddy.Tests.csproj -c Release
```

In the plugin installer, development plugins use the DLL at `bin\Release\MarketboardTooltip.dll`, not the ZIP in the `MarketboardTooltip` subfolder.
