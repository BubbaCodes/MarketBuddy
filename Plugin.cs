using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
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
    [PluginService] private static IAddonLifecycle Addons { get; set; } = null!;
    [PluginService] private static IFramework Framework { get; set; } = null!;

    private readonly Configuration config;
    private readonly MarketClient market;
    private readonly ItemTooltipPrices tooltipPrices = new(message => Log.Warning(message));
    private sealed record Fallback(ulong Hovered, string Text);
    private volatile Fallback? fallback;
    private string? lastFailedText;
    private string? lastTooltipError;
    private DateTime retryNativeAt;

    public Plugin()
    {
        config = Interface.GetPluginConfig() as Configuration ?? new Configuration();
        market = new MarketClient(ex => Log.Warning(ex, "Universalis lookup failed"));
        Commands.AddHandler("/marketbuddy", new CommandInfo((_, _) => Toggle())
        {
            HelpMessage = "Toggle Marketboard Tooltip item prices.",
        });
        Addons.RegisterListener(AddonEvent.PreRequestedUpdate, "ItemDetail", BeforeTooltipUpdate);
        Addons.RegisterListener(AddonEvent.PreFinalize, "ItemDetail", BeforeTooltipFinalize);
        Framework.Update += UpdateTooltip;
        Interface.UiBuilder.Draw += Draw;
    }

    private void Toggle()
    {
        config.Enabled = !config.Enabled;
        Interface.SavePluginConfig(config);
        Chat.Print($"[Marketboard Tooltip] Tooltip prices {(config.Enabled ? "enabled" : "disabled")}.");
    }

    private void UpdateTooltip(IFramework framework)
    {
        var tooltip = GameGui.GetAddonByName("ItemDetail");
        var hovered = GameGui.HoveredItem;
        var player = Objects.LocalPlayer;
        if (!config.Enabled || GameGui.GameUiHidden || tooltip.IsNull || !tooltip.IsVisible ||
            hovered == 0 || hovered >= 2_000_000 || player == null)
        {
            market.Stop();
            tooltipPrices.Clear();
            fallback = null;
            return;
        }

        var item = (uint)(hovered % 1_000_000);
        if (item == 0 || !Data.GetExcelSheet<Item>().TryGetRow(item, out var itemRow) ||
            itemRow.IsUntradable || itemRow.ItemSearchCategory.RowId == 0)
        {
            market.Stop();
            tooltipPrices.Clear();
            fallback = null;
            return;
        }

        var home = player.HomeWorld.RowId;
        var current = player.CurrentWorld.RowId;
        if (home == 0 || current == 0 || !player.CurrentWorld.IsValid || !player.HomeWorld.IsValid)
        {
            market.Stop();
            tooltipPrices.Clear();
            fallback = null;
            return;
        }
        market.Select(item, home, current);
        var homeResult = market.Get(item, home);
        var currentResult = market.Get(item, current, true);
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
            "Marketboard Tooltip | price per item",
            Section($"Home: {player.HomeWorld.Value.Name}", homeResult, p => p.World),
            Section($"Current: {player.CurrentWorld.Value.Name}", currentResult, p => p.World),
            Section($"Data center: {dcName}", currentResult, p => p.DataCenter),
            Section($"Region: {region}", currentResult, p => p.Region),
            "Universalis data may be stale.",
        };
        var text = string.Join("\n", lines);
        if (lastFailedText == text && DateTime.UtcNow < retryNativeAt)
        {
            fallback = new Fallback(hovered, text);
            return;
        }
        if (tooltipPrices.TryShow(tooltip.Address, text, out var error))
        {
            lastFailedText = null;
            lastTooltipError = null;
            fallback = null;
            return;
        }
        if (lastTooltipError != error)
            Log.Warning("Using adjacent market panel: {Reason}", error ?? "Unknown tooltip error.");
        lastTooltipError = error;
        lastFailedText = text;
        retryNativeAt = DateTime.UtcNow.AddSeconds(2);
        fallback = new Fallback(hovered, text);
    }

    private void Draw()
    {
        var panel = fallback;
        var tooltip = GameGui.GetAddonByName("ItemDetail");
        if (panel == null || !config.Enabled || GameGui.GameUiHidden || tooltip.IsNull ||
            !tooltip.IsVisible || GameGui.HoveredItem != panel.Hovered)
            return;
        var text = panel.Text;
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
        ImGui.PushStyleColor(ImGuiCol.WindowBg, new Vector4(0.04f, 0.04f, 0.04f, 1f));
        ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, 1f, 1f, 1f));
        var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove |
                    ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoSavedSettings |
                    ImGuiWindowFlags.NoInputs | ImGuiWindowFlags.NoFocusOnAppearing |
                    ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoDocking;
        if (ImGui.Begin("Marketboard Tooltip###MarketBuddyTooltip", flags))
            ImGui.TextUnformatted(text);
        ImGui.End();
        ImGui.PopStyleColor(2);
    }

    private static string Section(string title, MarketResult? result, Func<MarketPrices, QualityPrices> select)
    {
        if (result == null)
            return $"{title}\n  Loading...";
        if (result.Error != null)
            return $"{title}\n  {result.Error}";
        var prices = select(result.Prices!);
        return $"{title}\n  NQ: {Describe(prices.Nq)}\n  HQ: {Describe(prices.Hq)}";
    }

    private static string Describe(Listing? listing)
    {
        if (listing == null)
            return "No listing reported";
        var world = listing.WorldId == 0 ? "world unknown" :
            Data.GetExcelSheet<World>().TryGetRow(listing.WorldId, out var row)
                ? row.Name.ToString()
                : $"world #{listing.WorldId}";
        var age = listing.UpdatedAt is { } updated ? Age(updated) : "age unknown";
        var quantity = listing.Quantity is { } count ? count.ToString("N0") :
            listing.QuantityError == null ? "unknown" : $"unknown: {listing.QuantityError}";
        return $"{listing.Price:N0} gil | stack {quantity} | {world} | {age}";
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
        Framework.RunOnFrameworkThread(() =>
        {
            Framework.Update -= UpdateTooltip;
            Addons.UnregisterListener(BeforeTooltipUpdate);
            Addons.UnregisterListener(BeforeTooltipFinalize);
            tooltipPrices.Dispose();
        }).GetAwaiter().GetResult();
        Commands.RemoveHandler("/marketbuddy");
        market.Dispose();
    }

    private void BeforeTooltipUpdate(AddonEvent type, AddonArgs args) => tooltipPrices.Restore(args.Addon.Address);

    private void BeforeTooltipFinalize(AddonEvent type, AddonArgs args)
    {
        fallback = null;
        tooltipPrices.Remove(args.Addon.Address);
    }
}
