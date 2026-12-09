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

    /// <summary>Is this button there, visible and enabled?</summary>
    public static bool IsButtonEnabled(AtkUnitBase* addon, uint nodeId)
    {
        if (addon == null) return false;
        var button = addon->GetComponentButtonById(nodeId);
        return button != null && button->IsEnabled && button->OwnerNode->AtkResNode.IsVisible();
    }

    /// <summary>
    /// Sets a checkbox and tells its window, like a click would. The box's state is set first and
    /// then the click event is sent, so the window reads the new state when it handles the event
    /// (doing it the other way round leaves the box looking ticked while the window thinks it isn't).
    /// The event is sent even if the box already shows the wanted state, so the window always hears
    /// about it. Returns false if the checkbox isn't there or can't be used.
    /// </summary>
    public static bool SetCheckBox(AtkUnitBase* addon, uint nodeId, bool ticked)
    {
        if (addon == null) return false;
        var node = addon->GetComponentNodeById(nodeId);
        if (node == null) return false;
        var box = node->GetAsAtkComponentCheckBox();
        if (box == null || !box->IsEnabled || !box->OwnerNode->AtkResNode.IsVisible()) return false;

        var evt = box->OwnerNode->AtkResNode.AtkEventManager.Event;
        if (evt == null) return false;
        box->SetChecked(ticked);
        var data = stackalloc AtkEventData[1];
        addon->ReceiveEvent(evt->State.EventType, (int)evt->Param, evt, data);
        return true;
    }
}
