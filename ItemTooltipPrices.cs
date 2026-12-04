using System;
using FFXIVClientStructs.FFXIV.Client.System.Memory;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace MarketBuddy;

// Native tooltip node integration adapted from Price Insight; see THIRD_PARTY_NOTICES.md.
internal sealed unsafe class ItemTooltipPrices(Action<string> reportError) : IDisposable
{
    private const uint NodeId = 0x4D425450;
    private AtkUnitBase* addon;
    private AtkTextNode* textNode;
    private int addedHeight;
    private string? displayedText;
    private short originalY;
    private short adjustedY;
    private bool moved;
    private bool layoutFault;
    private int displayedScreenHeight;
    private ushort displayedWidth;

    public bool TryShow(nint address, string text, out string? error)
    {
        error = null;
        var target = (AtkUnitBase*)address;
        if (target == null)
        {
            error = "Item tooltip is unavailable.";
            return false;
        }
        if (addon != target)
        {
            if (addon != null)
                Remove((nint)addon);
            addon = target;
        }
        if (layoutFault)
        {
            error = "Item tooltip layout could not be restored.";
            return false;
        }

        var footer = target->GetNodeById(2);
        var style = target->GetTextNodeById(44);
        var window = target->WindowNode;
        var stage = AtkStage.Instance();
        if (footer == null || footer->ParentNode == null || style == null || window == null ||
            window->Component == null || window->Component->UldManager.RootNode == null ||
            window->Component->UldManager.RootNode->PrevSiblingNode == null ||
            target->RootNode == null || stage == null || stage->ScreenSize.Height <= 0 ||
            window->AtkResNode.Width <= 32)
        {
            Restore(address);
            error = "Item tooltip layout is unavailable.";
            return false;
        }

        if (textNode == null)
        {
            if (target->GetNodeById(NodeId) != null)
            {
                error = "Item tooltip node ID is already in use.";
                return false;
            }
            var space = IMemorySpace.GetUISpace();
            if (space == null || (textNode = space->Create<AtkTextNode>()) == null)
            {
                error = "Could not allocate an item tooltip node.";
                return false;
            }
            var node = &textNode->AtkResNode;
            node->NodeId = NodeId;
            node->Type = NodeType.Text;
            node->NodeFlags = NodeFlags.AnchorLeft | NodeFlags.AnchorTop;
            node->X = 16;
            node->Color = style->AtkResNode.Color;
            textNode->TextColor = style->TextColor;
            textNode->EdgeColor = style->EdgeColor;
            textNode->FontSize = 12;
            textNode->LineSpacing = 18;
            textNode->TextFlags = TextFlags.MultiLine | TextFlags.AutoAdjustNodeSize | TextFlags.Edge;
            node->ParentNode = footer->ParentNode;
            node->PrevSiblingNode = footer->PrevSiblingNode;
            node->NextSiblingNode = footer;
            if (node->PrevSiblingNode != null)
                node->PrevSiblingNode->NextSiblingNode = node;
            footer->PrevSiblingNode = node;
            node->ToggleVisibility(false);
            target->UldManager.UpdateDrawNodeList();
        }

        if (addedHeight != 0 && displayedText == text &&
            displayedScreenHeight == stage->ScreenSize.Height && displayedWidth == window->AtkResNode.Width)
            return true;
        Restore(address);
        if (layoutFault)
        {
            error = "Item tooltip layout could not be restored.";
            return false;
        }
        var wrapped = TooltipLayout.Wrap(text, window->AtkResNode.Width - 32, Measure);
        if (wrapped == null)
        {
            error = "Market text cannot fit inside the item tooltip.";
            return false;
        }
        textNode->SetText(wrapped);
        textNode->ResizeNodeForCurrentText();
        var extra = textNode->AtkResNode.Height + 4;
        var background = window->Component->UldManager.RootNode;
        if (window->AtkResNode.Height + extra > ushort.MaxValue ||
            background->Height + extra > ushort.MaxValue ||
            background->PrevSiblingNode->Height + extra > ushort.MaxValue ||
            target->RootNode->Height + extra > ushort.MaxValue)
        {
            error = "Market text is too tall for the item tooltip.";
            return false;
        }

        var windowHeight = window->AtkResNode.Height;
        var backgroundHeight = background->Height;
        var borderHeight = background->PrevSiblingNode->Height;
        var rootHeight = target->RootNode->Height;
        textNode->AtkResNode.SetYFloat(windowHeight - 8);
        textNode->AtkResNode.ToggleVisibility(true);
        window->SetHeight((ushort)(windowHeight + extra));
        window->AtkResNode.SetHeight(window->Height);
        background->SetHeight((ushort)(backgroundHeight + extra));
        background->PrevSiblingNode->SetHeight((ushort)(borderHeight + extra));
        target->RootNode->SetHeight((ushort)(rootHeight + extra));
        footer->SetYFloat(footer->Y + extra);
        addedHeight = extra;

        var y = TooltipLayout.FitY(target->Y, target->GetScaledHeight(true), stage->ScreenSize.Height);
        if (y == null)
        {
            Restore(address);
            error = "Expanded item tooltip cannot fit on screen.";
            return false;
        }
        if (y.Value != target->Y)
        {
            originalY = target->Y;
            adjustedY = y.Value;
            target->SetPosition(target->X, adjustedY);
            moved = true;
        }
        displayedText = text;
        displayedScreenHeight = stage->ScreenSize.Height;
        displayedWidth = window->AtkResNode.Width;
        return true;
    }

    private int Measure(string value)
    {
        textNode->SetText(value);
        textNode->ResizeNodeForCurrentText();
        return textNode->AtkResNode.Width;
    }

    public void Restore(nint address)
    {
        if (addon == null || addon != (AtkUnitBase*)address || addedHeight == 0)
            return;
        var footer = addon->GetNodeById(2);
        var window = addon->WindowNode;
        if (textNode != null)
            textNode->AtkResNode.ToggleVisibility(false);
        if (footer == null || window == null || window->Component == null ||
            window->Component->UldManager.RootNode == null ||
            window->Component->UldManager.RootNode->PrevSiblingNode == null || addon->RootNode == null)
        {
            reportError("Could not restore the item tooltip layout.");
            layoutFault = true;
        }
        else
        {
            var background = window->Component->UldManager.RootNode;
            if (window->AtkResNode.Height < addedHeight || background->Height < addedHeight ||
                background->PrevSiblingNode->Height < addedHeight || addon->RootNode->Height < addedHeight)
            {
                reportError("Item tooltip dimensions changed unexpectedly; cannot restore its layout.");
                layoutFault = true;
            }
            else
            {
                var height = (ushort)(window->AtkResNode.Height - addedHeight);
                var backgroundHeight = (ushort)(background->Height - addedHeight);
                var borderHeight = (ushort)(background->PrevSiblingNode->Height - addedHeight);
                var rootHeight = (ushort)(addon->RootNode->Height - addedHeight);
                window->SetHeight(height);
                window->AtkResNode.SetHeight(height);
                background->SetHeight(backgroundHeight);
                background->PrevSiblingNode->SetHeight(borderHeight);
                addon->RootNode->SetHeight(rootHeight);
                footer->SetYFloat(footer->Y - addedHeight);
            }
        }
        if (moved && addon->Y == adjustedY)
            addon->SetPosition(addon->X, originalY);
        moved = false;
        addedHeight = 0;
        displayedText = null;
    }

    public void Clear()
    {
        if (addon != null)
            Restore((nint)addon);
    }

    public void Remove(nint address)
    {
        if (addon == null || addon != (AtkUnitBase*)address)
            return;
        Restore(address);
        if (textNode != null)
        {
            var node = &textNode->AtkResNode;
            if (node->ParentNode != null && node->ParentNode->ChildNode == node)
                node->ParentNode->ChildNode = node->PrevSiblingNode;
            if (node->PrevSiblingNode != null)
                node->PrevSiblingNode->NextSiblingNode = node->NextSiblingNode;
            if (node->NextSiblingNode != null)
                node->NextSiblingNode->PrevSiblingNode = node->PrevSiblingNode;
            addon->UldManager.UpdateDrawNodeList();
            node->Destroy(true);
        }
        addon = null;
        textNode = null;
        layoutFault = false;
    }

    public void Dispose()
    {
        if (addon != null)
            Remove((nint)addon);
    }
}
