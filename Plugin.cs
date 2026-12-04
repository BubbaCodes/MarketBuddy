using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Command;
using Dalamud.Interface.Utility;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace MarketBuddy;

public sealed class Plugin : IDalamudPlugin
{
    [PluginService] private static IDalamudPluginInterface Interface { get; set; } = null!;
    [PluginService] private static ICommandManager Commands { get; set; } = null!;
    [PluginService] private static IGameGui GameGui { get; set; } = null!;
    [PluginService] private static IObjectTable Objects { get; set; } = null!;
    [PluginService] private static IDataManager Data { get; set; } = null!;
    [PluginService] private static IChatGui Chat { get; set; } = null!;
    [PluginService] private static IPluginLog Log { get; set; } = null!;

    private readonly Configuration config;
    private readonly MarketClient market;

    public Plugin()
    {
        config = Interface.GetPluginConfig() as Configuration ?? new Configuration();
        market = new MarketClient(ex => Log.Warning(ex, "Universalis lookup failed"));
        Commands.AddHandler("/marketbuddy", new CommandInfo((_, _) => Toggle())
        {
            HelpMessage = "Toggle Market Buddy item tooltip prices.",
        });
        Interface.UiBuilder.Draw += Draw;
    }

    private void Toggle()
    {
        config.Enabled = !config.Enabled;
        Interface.SavePluginConfig(config);
        if (!config.Enabled)
            market.Stop();
        Chat.Print($"[Market Buddy] Tooltip prices {(config.Enabled ? "enabled" : "disabled")}.");
    }

    private void Draw()
    {
        var tooltip = GameGui.GetAddonByName("ItemDetail");
        var hovered = GameGui.HoveredItem;
        var player = Objects.LocalPlayer;
        if (!config.Enabled || GameGui.GameUiHidden || tooltip.IsNull || !tooltip.IsVisible ||
            hovered == 0 || hovered >= 2_000_000 || player == null)
        {
            market.Stop();
            return;
        }

        var item = (uint)(hovered % 1_000_000);
        if (item == 0 || !Data.GetExcelSheet<Item>().TryGetRow(item, out var itemRow) ||
            itemRow.IsUntradable || itemRow.ItemSearchCategory.RowId == 0)
        {
            market.Stop();
            return;
        }

        var home = player.HomeWorld.RowId;
        var current = player.CurrentWorld.RowId;
        if (home == 0 || current == 0 || !player.CurrentWorld.IsValid || !player.HomeWorld.IsValid)
        {
            market.Stop();
            return;
        }
        market.Select(item, home, current);
        var homeResult = market.Get(item, home);
        var currentResult = market.Get(item, current);
        var dc = player.CurrentWorld.Value.DataCenter;
        var dcName = dc.IsValid ? dc.Value.Name.ToString() : "Current data center";
        var region = dc.IsValid ? dc.Value.Region.RowId switch
        {
            1 => "Japan",
            2 => "North America",
            3 => "Europe",
            4 => "Oceania",
            _ => "Current region",
        } : "Current region";
        var lines = new[]
        {
            "Market Buddy  |  gil per item",
            $"Home ({player.HomeWorld.Value.Name}): {Describe(homeResult, p => p.World)}",
            $"Current ({player.CurrentWorld.Value.Name}): {Describe(currentResult, p => p.World)}",
            $"{dcName}: {Describe(currentResult, p => p.DataCenter)}",
            $"{region}: {Describe(currentResult, p => p.Region)}",
            "Universalis community data; prices may be stale.",
        };
        var text = string.Join("\n", lines);
        var size = ImGui.CalcTextSize(text) + ImGui.GetStyle().WindowPadding * 2;
        var viewport = ImGui.GetMainViewport();
        var left = viewport.WorkPos.X;
        var top = viewport.WorkPos.Y;
        var right = left + viewport.WorkSize.X;
        var bottom = top + viewport.WorkSize.Y;
        var x = tooltip.X + tooltip.ScaledWidth + 6;
        if (x + size.X > right)
            x = tooltip.X - size.X - 6;
        var y = (float)tooltip.Y;
        if (x < left)
        {
            x = tooltip.X;
            y = tooltip.Y + tooltip.ScaledHeight + 6;
            if (y + size.Y > bottom)
                y = tooltip.Y - size.Y - 6;
        }
        x = Math.Clamp(x, left, Math.Max(left, right - size.X));
        y = Math.Clamp(y, top, Math.Max(top, bottom - size.Y));

        ImGuiHelpers.ForceNextWindowMainViewport();
        ImGui.SetNextWindowPos(new Vector2(x, y), ImGuiCond.Always);
        ImGui.SetNextWindowBgAlpha(0.94f);
        var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove |
                    ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoSavedSettings |
                    ImGuiWindowFlags.NoInputs | ImGuiWindowFlags.NoFocusOnAppearing |
                    ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoDocking;
        if (ImGui.Begin("Market Buddy###MarketBuddyTooltip", flags))
            ImGui.TextUnformatted(text);
        ImGui.End();
    }

    private static string Describe(MarketResult? result, Func<MarketPrices, Listing?> select)
    {
        if (result == null)
            return "Loading...";
        if (result.Error != null)
            return result.Error;
        var listing = select(result.Prices!);
        if (listing == null)
            return "No listing reported";
        var world = listing.WorldId == 0 ? "world unknown" :
            Data.GetExcelSheet<World>().TryGetRow(listing.WorldId, out var row)
                ? row.Name.ToString()
                : $"world #{listing.WorldId}";
        var age = listing.UpdatedAt is { } updated ? Age(updated) : "age unknown";
        return $"{listing.Price:N0} ({(listing.HighQuality ? "HQ" : "NQ")}, {world}, {age})";
    }

    private static string Age(DateTimeOffset updated)
    {
        var age = DateTimeOffset.UtcNow - updated;
        if (age < TimeSpan.Zero)
            return "future timestamp";
        if (age.TotalMinutes < 1)
            return "updated just now";
        if (age.TotalHours < 1)
            return $"updated {(int)age.TotalMinutes}m ago";
        if (age.TotalDays < 1)
            return $"updated {(int)age.TotalHours}h ago";
        return $"updated {(int)age.TotalDays}d ago";
    }

    public void Dispose()
    {
        Interface.UiBuilder.Draw -= Draw;
        Commands.RemoveHandler("/marketbuddy");
        market.Dispose();
    }
}
