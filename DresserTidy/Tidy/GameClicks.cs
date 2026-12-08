using FFXIVClientStructs.FFXIV.Component.GUI;

namespace DresserTidy.Tidy;

/// <summary>
/// Clicks buttons in the game's own windows by sending the button's own click event, exactly as a
/// mouse click would. Technique and node ids from ECommons (MIT licence,
/// https://github.com/NightmareXIV/ECommons): AddonMaster.MiragePrismPrismSetConvert(C) and ClickHelper.
/// </summary>
public static unsafe class GameClicks
{
    // Outfit Glamour Creation window (MiragePrismPrismSetConvert)
    public const uint StoreAsGlamourButton = 27;

    // Its confirmation (MiragePrismPrismSetConvertC)
    public const uint StoreAsOutfitCheckBox = 4;
    public const uint YesButton = 6;

    public static AtkUnitBase* Addon(string name)
    {
        var a = Plugin.GameGui.GetAddonByName(name);
        if (a.IsNull || !a.IsVisible) return null;
        var unit = (AtkUnitBase*)a.Address;
        return unit->IsReady ? unit : null;
    }

    /// <summary>Click a button if it's visible and enabled. Returns false if it couldn't be clicked.</summary>
    public static bool ClickButton(AtkUnitBase* addon, uint nodeId)
    {
        if (addon == null) return false;
        var button = addon->GetComponentButtonById(nodeId);
        if (button == null || !button->IsEnabled || !button->OwnerNode->AtkResNode.IsVisible()) return false;

        var res = button->OwnerNode->AtkResNode;
        var evt = res.AtkEventManager.Event;
        if (evt == null) return false;
        addon->ReceiveEvent(evt->State.EventType, (int)evt->Param, evt);
        return true;
    }

    /// <summary>Tick a checkbox if it isn't already ticked. Returns true if it's ticked afterwards.</summary>
    public static bool Tick(AtkUnitBase* addon, uint nodeId)
    {
        if (addon == null) return false;
        var node = addon->GetComponentNodeById(nodeId);
        if (node == null) return false;
        var box = node->GetAsAtkComponentCheckBox();
        if (box == null || !box->IsEnabled || !box->OwnerNode->AtkResNode.IsVisible()) return false;
        if (box->IsChecked) return true;

        var res = box->OwnerNode->AtkResNode;
        var evt = res.AtkEventManager.Event;
        if (evt == null) return false;
        var data = stackalloc AtkEventData[1];
        addon->ReceiveEvent(evt->State.EventType, (int)evt->Param, evt, data);
        box->SetChecked(true);
        return true;
    }
}
