using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using DresserTidy.Tidy;

namespace DresserTidy.Windows;

public sealed class MainWindow : Window
{
    private readonly Plugin plugin;
    private ScanResult? scan;

    /// <summary>Ticked dresser slots, shared across tabs.</summary>
    private readonly HashSet<uint> ticked = new();
    private bool wasOpen;

    /// <summary>Skip reasons by dresser slot, shown in Notes after a run.</summary>
    private readonly Dictionary<uint, string> skipNotes = new();
    private DateTime? refreshAt;

    public MainWindow(Plugin plugin)
        : base($"Dresser Tidy v{typeof(MainWindow).Assembly.GetName().Version?.ToString(3)}###DresserTidyMain")
    {
        this.plugin = plugin;
        Size = new Vector2(780, 560);
        SizeCondition = ImGuiCond.FirstUseEver;
        plugin.Restorer.Finished += OnRestoreFinished;
        plugin.Outfitter.Finished += () =>
        {
            Refresh();
            refreshAt = DateTime.UtcNow.AddSeconds(1.5);
        };
    }

    public override void OnOpen() => Refresh();

    private void OnRestoreFinished()
    {
        Refresh();
        ApplySkipped();
        // The dresser list can lag behind the server for a moment; look again shortly.
        refreshAt = DateTime.UtcNow.AddSeconds(1.5);
    }

    /// <summary>Re-tick skipped items (found by item, since dresser slots can shift) and note why.</summary>
    private void ApplySkipped()
    {
        if (scan?.Error != null) return;
        skipNotes.Clear();
        foreach (var (item, reason) in plugin.Restorer.Skipped)
        {
            var match = scan!.Items.FirstOrDefault(i => i.RawId == item.RawId && !i.IsOutfit && !skipNotes.ContainsKey(i.Index));
            if (match == null) continue; // it did leave the dresser after all
            ticked.Add(match.Index);
            skipNotes[match.Index] = reason;
        }
    }

    public void Refresh()
    {
        try
        {
            scan = DresserScan.Scan();
        }
        catch (Exception e)
        {
            Plugin.Log.Error(e, "Dresser scan failed");
            scan = ScanResult.Fail($"Something went wrong reading your dresser: {e.Message}");
        }
        // Drop ticks for slots that no longer hold what they did.
        if (scan.Error == null)
        {
            var present = scan.Items.Where(i => !i.IsOutfit).Select(i => i.Index).ToHashSet();
            ticked.RemoveWhere(i => !present.Contains(i));
        }
    }

    public override void Draw()
    {
        if (refreshAt is { } at && DateTime.UtcNow >= at && !plugin.Busy)
        {
            refreshAt = null;
            Refresh();
            ApplySkipped();
        }

        var open = DresserScan.DresserOpen;
        if (open != wasOpen && !plugin.Busy)
        {
            wasOpen = open;
            Refresh();
        }

        if (scan == null) Refresh();
        var s = scan!;
        if (s.Error != null)
        {
            ImGui.TextColored(ImGuiColors.DalamudYellow, s.Error);
            if (ImGui.Button("Try again")) Refresh();
            return;
        }

        DrawHeader(s);
        var outfitter = plugin.Outfitter;
        if (outfitter.NeedsYou)
        {
            // Only when the plugin has actually stopped clicking: say why and what to do.
            ImGui.Spacing();
            var why = outfitter.HandOverReason is { } r ? $"The plugin stopped because {r}. " : "";
            ImGui.TextColored(ImGuiColors.DalamudYellow,
                $"Your turn: {why}In the game's Outfit Glamour window for {outfitter.CurrentOutfit}, check the pieces, then click \"Store as Glamour\" and \"Yes\".");
            ImGui.TextDisabled($"Outfit {outfitter.OutfitsDone + 1} of {outfitter.OutfitsTotal}. The run carries on once it's stored. Close that window to stop.");
        }
        else if (outfitter.WaitingForYou)
        {
            ImGui.Spacing();
            ImGui.TextDisabled($"Storing {outfitter.CurrentOutfit} for you (outfit {outfitter.OutfitsDone + 1} of {outfitter.OutfitsTotal}). Close the game's Outfit Glamour window to stop.");
        }
        ImGui.Separator();

        using var tabs = ImRaii.TabBar("tabs");
        if (!tabs) return;

        Tab($"Not on a plate ({s.Items.Count(i => !i.IsOnPlate)})###plates", () => DrawNotOnPlate(s));
        Tab($"Outfits (save {s.Outfits.Sum(o => Math.Max(0, o.SlotsSaved))})###outfits", () => DrawOutfits(s));
        Tab($"Missing pieces ({s.PartialOutfits.Sum(o => o.Missing.Count)})###missing", () => DrawMissing(s));
        Tab($"Lookalikes ({s.Lookalikes.Sum(g => g.Items.Count - 1)})###lookalikes", () => DrawLookalikes(s));
        Tab($"Rebuyable ({s.Items.Count(i => i.GilPrice != null)})###rebuy", () => DrawRebuyable(s));
        Tab($"Can't wear ({s.Items.Count(i => i.CantWearReason != null)})###cantwear", () => DrawCantWear(s));
        Tab($"Armoire ({s.Items.Count(i => i.ArmoireId != null && !i.AlreadyInArmoire)})###armoire", () => DrawArmoire(s));
    }

    private static void Tab(string label, Action draw)
    {
        using var tab = ImRaii.TabItem(label);
        if (tab) draw();
    }

    // ------------------------------------------------------------------------------------------

    private void DrawHeader(ScanResult s)
    {
        var used = s.UsedSlots;
        var colour = used >= 780 ? ImGuiColors.DalamudOrange : ImGuiColors.DalamudWhite;
        ImGui.TextColored(colour, $"Dresser: {used} / {DresserScan.Capacity}");
        ImGui.SameLine();
        ImGui.TextDisabled($"· ticked: {ticked.Count} (frees {ticked.Count})");

        var running = plugin.Busy;
        var dresserOpen = DresserScan.DresserOpen;
        ImGui.SameLine(0, 20 * ImGuiHelpers.GlobalScale);
        using (ImRaii.Disabled(running || ticked.Count == 0 || !dresserOpen))
        {
            if (ImGui.Button($"Restore {ticked.Count} ticked###restore"))
            {
                var items = s.Items.Where(i => ticked.Contains(i.Index) && !i.IsOutfit).ToList();
                plugin.Restorer.Start(items, plugin.Configuration.RestoreDelayMs);
                ticked.Clear();
                skipNotes.Clear();
            }
        }
        if (!dresserOpen && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("Open the glamour dresser to restore items.");
        ImGui.SameLine();
        if (running)
        {
            if (ImGui.Button("Stop"))
            {
                plugin.Restorer.Abort("stopped by you");
                plugin.Outfitter.Abort("stopped by you");
            }
        }
        else if (ImGui.Button("Refresh"))
        {
            Refresh();
        }
        ImGui.SameLine();
        if (ImGui.Button("Untick all")) ticked.Clear();
        ImGui.SameLine();
        var delay = plugin.Configuration.RestoreDelayMs;
        ImGui.SetNextItemWidth(120 * ImGuiHelpers.GlobalScale);
        if (ImGui.SliderInt("Pause (ms)", ref delay, 300, 3000))
        {
            plugin.Configuration.RestoreDelayMs = delay;
            plugin.Configuration.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Pause between restores, after each item has arrived in your inventory.\nRaise it if items are still being skipped.");

        var free = RestoreQueue.FreeBagSlots();
        ImGui.TextDisabled($"Restoring is free and puts items in your bags or Armoury Chest ({free} free bag slots). Outfit glamours aren't restored by this plugin.");
        if (ticked.Count > free)
            ImGui.TextColored(ImGuiColors.DalamudOrange, $"You've ticked more than you have bag space for. Extra items will be skipped.");

        var o = plugin.Outfitter;
        if (!string.IsNullOrEmpty(o.Status) && (o.IsRunning || !plugin.Restorer.IsRunning))
        {
            ImGui.TextDisabled(o.Status);
            if (o.Problems.Count > 0 && !o.IsRunning)
            {
                ImGui.SameLine();
                ImGui.TextColored(ImGuiColors.DalamudOrange, "(hover for notes)");
                if (ImGui.IsItemHovered()) ImGui.SetTooltip(string.Join("\n", o.Problems.Take(30)));
            }
        }

        var r = plugin.Restorer;
        if (!string.IsNullOrEmpty(r.Status) && !o.IsRunning)
        {
            ImGui.TextDisabled(r.Status);
            if (r.Failed.Count > 0 && !r.IsRunning)
            {
                ImGui.SameLine();
                ImGui.TextColored(ImGuiColors.DalamudOrange, "(hover for skipped)");
                if (ImGui.IsItemHovered()) ImGui.SetTooltip(string.Join("\n", r.Failed.Take(30)));
            }
        }
    }

    // ---- Tabs --------------------------------------------------------------------------------

    private void DrawNotOnPlate(ScanResult s)
    {
        Explain("Dresser items that none of your 20 glamour plates use. Anything you stored \"just in case\" ends up here.");
        if (!s.PlatesLoaded)
        {
            ImGui.TextColored(ImGuiColors.DalamudYellow,
                "Your glamour plates aren't loaded yet. Open \"Edit Glamour Plates\" from the dresser once, then press Refresh.");
            return;
        }
        var items = s.Items.Where(i => !i.IsOnPlate).OrderBy(i => i.SlotName).ThenBy(i => i.Name).ToList();
        SelectButtons(items);
        ItemTable("noplate", items, false, ("Notes", i => Notes(i)));
    }

    private void DrawOutfits(ScanResult s)
    {
        Explain("Loose dresser items that belong to an outfit glamour. An outfit takes one dresser slot for the whole set. " +
                "To condense: restore the pieces, then store them again with the dresser's Outfit Glamour button " +
                "(one glamour prism per piece). For an outfit already in your dresser, use \"Add Missing Outfit Gear\".");
        if (s.Outfits.Count == 0)
        {
            ImGui.Text("No outfit savings found.");
            return;
        }

        var cfg = plugin.Configuration;
        var skipArmoire = cfg.OutfitsSkipArmoireItems;
        if (ImGui.Checkbox("Keep armoire items out of outfits", ref skipArmoire))
        {
            cfg.OutfitsSkipArmoireItems = skipArmoire;
            cfg.Save();
            Refresh();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Pieces the armoire accepts belong in the armoire (free, no size limit) rather than an outfit.\nUse the Armoire tab for them.");
        ImGui.SameLine();
        var skipGearset = cfg.OutfitsSkipGearsetItems;
        if (ImGui.Checkbox("Keep gearset and worn items out of outfits", ref skipGearset))
        {
            cfg.OutfitsSkipGearsetItems = skipGearset;
            cfg.Save();
            Refresh();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Pieces saved in a gearset or that you're wearing are never put into an outfit.\nTurn off only if you really mean to move them.");

        DrawMakeOutfits(s.Outfits, "all");
        ImGui.Spacing();

        using var child = ImRaii.Child("outfits", Vector2.Zero);
        foreach (var o in s.Outfits)
        {
            using var id = ImRaii.PushId((int)o.OutfitId);
            var where = o.InventoryPieces.Count > 0 ? $"{o.LoosePieces.Count} in dresser + {o.InventoryPieces.Count} in your bags" : $"{o.LoosePieces.Count} loose";
            var saving = o.SlotsSaved > 0 ? $"saves {o.SlotsSaved} slot{(o.SlotsSaved == 1 ? "" : "s")}" : o.SlotsSaved == 0 ? "saves no slots" : "uses 1 slot";
            var header = $"{o.OutfitName}: {where} of {o.TotalPieces} pieces, {saving}" +
                         (o.OutfitAlreadyStored ? " (outfit already stored, add these to it)" : "");
            if (!ImGui.CollapsingHeader(header)) continue;
            DrawMakeOutfits([o], $"one{o.OutfitId}");
            ImGui.SameLine();
            if (ImGui.SmallButton("Tick these pieces"))
                foreach (var p in o.LoosePieces) ticked.Add(p.Index);
            ImGui.SameLine();
            if (ImGui.SmallButton("Untick"))
                foreach (var p in o.LoosePieces) ticked.Remove(p.Index);
            if (o.InventoryPieces.Count > 0)
                ImGui.TextDisabled("Already in your bags or Armoury Chest: " + string.Join(", ", o.InventoryPieces));
            if (o.LeftOut.Count > 0)
                ImGui.TextColored(ImGuiColors.DalamudYellow, "Left out: " + string.Join(", ", o.LeftOut));
            if (o.LoosePieces.Count > 0)
                ItemTable($"o{o.OutfitId}", o.LoosePieces, true, ("Notes", i => Notes(i)));
        }
    }

    private void DrawMissing(ScanResult s)
    {
        Explain("Outfit glamours in your dresser that are missing pieces, and how to get each one: crafted, sold by an NPC, " +
                "exchanged for currency, or on the market board. Anything else (drops, quests, achievements) is listed on " +
                "Garland Tools and Teamcraft; use the buttons. Outfits closest to complete are first.");
        if (s.PartialOutfits.Count == 0)
        {
            ImGui.Text("Every outfit glamour in your dresser is complete.");
            return;
        }

        var haveCount = s.PartialOutfits.Sum(o => o.Missing.Count(m => m.YouHaveIt != null));
        if (haveCount > 0)
            ImGui.TextColored(ImGuiColors.HealerGreen, $"You already have {haveCount} missing piece(s) somewhere. They're marked below.");

        using var child = ImRaii.Child("missing", Vector2.Zero);
        foreach (var o in s.PartialOutfits)
        {
            using var id = ImRaii.PushId((int)o.OutfitId);
            if (!ImGui.CollapsingHeader($"{o.Name}: {o.Have} of {o.Total}, missing {o.Missing.Count}")) continue;

            using var table = ImRaii.Table("m", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.Resizable,
                new Vector2(0, (o.Missing.Count + 1.3f) * (ImGui.GetTextLineHeightWithSpacing() * 1.6f)));
            if (!table) continue;
            ImGui.TableSetupColumn("Piece", ImGuiTableColumnFlags.WidthStretch, 3);
            ImGui.TableSetupColumn("Lv", ImGuiTableColumnFlags.WidthFixed, 30 * ImGuiHelpers.GlobalScale);
            ImGui.TableSetupColumn("How to get it", ImGuiTableColumnFlags.WidthStretch, 5);
            ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, 150 * ImGuiHelpers.GlobalScale);
            ImGui.TableHeadersRow();

            foreach (var m in o.Missing)
            {
                using var rid = ImRaii.PushId((int)m.ItemId);
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                var tex = Plugin.TextureProvider.GetFromGameIcon(new GameIconLookup(m.Icon)).GetWrapOrEmpty();
                ImGui.Image(tex.Handle, new Vector2(ImGui.GetTextLineHeight()));
                ImGui.SameLine();
                ImGui.Text(m.Name);

                ImGui.TableNextColumn();
                ImGui.Text(m.LevelEquip.ToString());

                ImGui.TableNextColumn();
                if (m.YouHaveIt != null)
                    ImGui.TextColored(ImGuiColors.HealerGreen, m.YouHaveIt);
                if (m.Sources.Count > 0)
                    ImGui.TextWrapped(string.Join(" · ", m.Sources));
                else if (m.YouHaveIt == null)
                    ImGui.TextDisabled("Not crafted, sold or tradeable: see the links");

                ImGui.TableNextColumn();
                if (ImGui.SmallButton("Garland Tools")) Dalamud.Utility.Util.OpenLink(ItemSources.GarlandToolsUrl(m.ItemId));
                ImGui.SameLine();
                if (ImGui.SmallButton("Teamcraft")) Dalamud.Utility.Util.OpenLink(ItemSources.TeamcraftUrl(m.ItemId));
            }
        }
    }

    private void DrawLookalikes(ScanResult s)
    {
        Explain("Items that use the same model, so they look identical: NQ and HQ copies, re-releases, recolours. " +
                "One per group is marked Keep: on a plate first, then most dye channels, then lowest level " +
                "(so it can glamour onto more gear).");
        if (s.Lookalikes.Count == 0)
        {
            ImGui.Text("No lookalikes found.");
            return;
        }

        if (ImGui.Button("Tick all extras"))
            foreach (var g in s.Lookalikes)
                foreach (var e in g.Extras.Where(e => !(plugin.Configuration.ProtectPlateItems && e.IsOnPlate))) ticked.Add(e.Index);

        using var child = ImRaii.Child("lookalikes", Vector2.Zero);
        var n = 0;
        foreach (var g in s.Lookalikes)
        {
            using var id = ImRaii.PushId(n++);
            var keep = g.Keep;
            ImGui.Spacing();
            ImGui.TextDisabled($"{keep.SlotName}: {g.Items.Count} look the same");
            ItemTable($"l{n}", g.Items.OrderByDescending(i => ReferenceEquals(i, keep)).ToList(), true,
                ("", i => ReferenceEquals(i, keep) ? "Keep" : ""),
                ("Dye", i => i.DyeCount == 0 ? "-" : $"{i.DyeCount} channel{(i.DyeCount > 1 ? "s" : "")}"),
                ("Notes", i => Notes(i)));
        }
    }

    private void DrawRebuyable(ScanResult s)
    {
        Explain("Items an NPC sells for gil, so you can buy them again later if you want them back. " +
                "(Some shops need a quest or achievement first.) Restore them, then sell or discard.");
        var items = s.Items.Where(i => i.GilPrice != null).OrderBy(i => i.GilPrice).ToList();
        SelectButtons(items);
        ItemTable("rebuy", items, false, ("Price", i => $"{i.GilPrice:N0} gil"), ("Notes", i => Notes(i)));
    }

    private void DrawCantWear(ScanResult s)
    {
        Explain("Gear locked to a race or gender your character isn't, so you can't use it as glamour.");
        var items = s.Items.Where(i => i.CantWearReason != null).ToList();
        SelectButtons(items);
        ItemTable("cantwear", items, false, ("Why", i => i.CantWearReason!), ("Notes", i => Notes(i)));
    }

    private void DrawArmoire(ScanResult s)
    {
        Explain("Items the armoire also accepts. The armoire is free and has no size limit, and armoire items can still go on " +
                "glamour plates. Restore them, then store them in the armoire (Sort Armoury Chest can do that for you).");
        if (!s.ArmoireLoaded)
            ImGui.TextColored(ImGuiColors.DalamudYellow,
                "The armoire hasn't been opened this session, so items already in it can't be filtered out yet.");
        var items = s.Items.Where(i => i.ArmoireId != null && !i.AlreadyInArmoire).ToList();
        SelectButtons(items);
        ItemTable("armoire", items, false, ("Notes", i => Notes(i)));
    }

    /// <summary>"Make outfit(s)" button with a confirmation showing prism cost, slots freed and dye loss.</summary>
    private void DrawMakeOutfits(List<OutfitCandidate> outfits, string id)
    {
        var pieces = outfits.Sum(o => o.PieceCount);
        var saves = outfits.Sum(o => Math.Max(0, o.SlotsSaved));
        var dyed = outfits.Sum(o => o.LoosePieces.Count(p => p.IsDyed));
        var onPlate = outfits.Sum(o => o.LoosePieces.Count(p => p.IsOnPlate));
        var prisms = OutfitQueue.PrismsOwned();
        var single = outfits.Count == 1;

        using (ImRaii.Disabled(plugin.Busy || !DresserScan.DresserOpen))
        {
            var label = single ? "Make this outfit" : $"Make all {outfits.Count} outfits";
            var clicked = single ? ImGui.SmallButton($"{label}###make{id}") : ImGui.Button($"{label}###make{id}");
            if (clicked) ImGui.OpenPopup($"confirm{id}");
        }
        if (!single)
        {
            ImGui.SameLine();
            ImGui.TextDisabled($"{pieces} pieces, about {pieces} prisms (you have {prisms}), frees about {saves} slots");
        }

        using var popup = ImRaii.Popup($"confirm{id}");
        if (!popup) return;

        ImGui.Text(single ? $"Make {outfits[0].OutfitName}?" : $"Make {outfits.Count} outfit glamours?");
        ImGui.Spacing();
        ImGui.BulletText($"Works through {pieces} piece(s), one outfit at a time, taking any that are in the dresser out first.");
        ImGui.BulletText($"Uses one glamour prism per piece: about {pieces}. You have {prisms}.");
        ImGui.BulletText($"Frees about {saves} dresser slot(s).");
        if (dyed > 0)
            ImGui.BulletText($"{dyed} piece(s) are dyed. Outfit glamours don't keep dyes.");
        if (onPlate > 0)
            ImGui.BulletText($"{onPlate} piece(s) are on a glamour plate. Outfit pieces can still go on plates, but check those plates afterwards.");
        ImGui.BulletText("For each outfit, the game's own Outfit Glamour window opens with your pieces selected.");
        var auto = plugin.Configuration.AutoConfirmOutfits;
        if (ImGui.Checkbox("Click \"Store as Glamour\" and \"Yes\" for me", ref auto))
        {
            plugin.Configuration.AutoConfirmOutfits = auto;
            plugin.Configuration.Save();
        }
        ImGui.TextDisabled(auto
            ? "    Each outfit is stored as soon as it's filled in. If a step doesn't work, it waits for you."
            : "    You check each outfit and click Store as Glamour, tick the outfit box, and Yes yourself.");
        ImGui.BulletText("Closing the Outfit Glamour window without storing stops the run. Nothing more is taken out.");
        if (prisms < pieces)
            ImGui.TextColored(ImGuiColors.DalamudOrange, "You don't have enough prisms for all of them. It will stop when you run out.");
        ImGui.Spacing();

        if (ImGui.Button("Make outfits"))
        {
            plugin.Outfitter.Start(outfits, plugin.Configuration.RestoreDelayMs, plugin.Configuration.AutoConfirmOutfits);
            ImGui.CloseCurrentPopup();
        }
        ImGui.SameLine();
        if (ImGui.Button("Cancel")) ImGui.CloseCurrentPopup();
    }

    // ---- Shared bits -------------------------------------------------------------------------

    private static void Explain(string text)
    {
        using (ImRaii.PushColor(ImGuiCol.Text, ImGuiColors.DalamudGrey))
            ImGui.TextWrapped(text);
        ImGui.Spacing();
    }

    private void SelectButtons(List<DresserItem> items)
    {
        var protect = plugin.Configuration.ProtectPlateItems;
        if (ImGui.Button(protect ? "Tick all (not on a plate)" : "Tick all"))
            foreach (var i in items.Where(i => !i.IsOutfit && !(protect && i.IsOnPlate))) ticked.Add(i.Index);
        ImGui.SameLine();
        if (ImGui.Button("Untick these"))
            foreach (var i in items) ticked.Remove(i.Index);
        ImGui.SameLine();
        var p = protect;
        if (ImGui.Checkbox("Skip plate items when ticking all", ref p))
        {
            plugin.Configuration.ProtectPlateItems = p;
            plugin.Configuration.Save();
        }
    }

    private string Notes(DresserItem i)
    {
        var notes = new List<string>();
        if (skipNotes.TryGetValue(i.Index, out var why)) notes.Add($"Skipped: {why}");
        if (i.IsOnPlate) notes.Add($"On plate {string.Join(", ", i.OnPlates)}");
        if (i.ArmoireId != null && !i.AlreadyInArmoire) notes.Add("Armoire OK");
        if (i.GilPrice != null) notes.Add("Rebuyable");
        if (i.OutfitId != null) notes.Add("Part of an outfit");
        if (i.CantWearReason != null) notes.Add("Can't wear");
        return string.Join(" · ", notes);
    }

    private void ItemTable(string id, List<DresserItem> items, bool fixedHeight, params (string Header, Func<DresserItem, string> Value)[] extra)
    {
        if (items.Count == 0)
        {
            ImGui.TextDisabled("Nothing here.");
            return;
        }

        var rowHeight = ImGui.GetTextLineHeightWithSpacing() + 2;
        var size = fixedHeight ? new Vector2(0, (items.Count + 1.3f) * rowHeight) : new Vector2(0, ImGui.GetContentRegionAvail().Y);
        var flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.Resizable | (fixedHeight ? 0 : ImGuiTableFlags.ScrollY);

        using var table = ImRaii.Table(id, 4 + extra.Length, flags, size);
        if (!table) return;
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, 24 * ImGuiHelpers.GlobalScale);
        ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch, 3);
        ImGui.TableSetupColumn("Slot", ImGuiTableColumnFlags.WidthFixed, 70 * ImGuiHelpers.GlobalScale);
        ImGui.TableSetupColumn("Lv", ImGuiTableColumnFlags.WidthFixed, 30 * ImGuiHelpers.GlobalScale);
        foreach (var (header, _) in extra)
            ImGui.TableSetupColumn(header, ImGuiTableColumnFlags.WidthStretch, 2);
        ImGui.TableHeadersRow();

        foreach (var i in items)
        {
            using var rid = ImRaii.PushId((int)i.Index);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            using (ImRaii.Disabled(i.IsOutfit))
            {
                var t = ticked.Contains(i.Index);
                if (ImGui.Checkbox("##t", ref t))
                {
                    if (t) ticked.Add(i.Index);
                    else ticked.Remove(i.Index);
                }
            }
            if (i.IsOutfit && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("Outfit glamours can be restored from the dresser's own menu.");

            ImGui.TableNextColumn();
            var tex = Plugin.TextureProvider.GetFromGameIcon(new GameIconLookup(i.Icon, i.IsHq)).GetWrapOrEmpty();
            ImGui.Image(tex.Handle, new Vector2(ImGui.GetTextLineHeight()));
            ImGui.SameLine();
            if (skipNotes.ContainsKey(i.Index))
                ImGui.TextColored(ImGuiColors.DalamudOrange, i.DisplayName);
            else if (i.IsOnPlate)
                ImGui.TextColored(ImGuiColors.HealerGreen, i.DisplayName);
            else
                ImGui.Text(i.DisplayName);

            ImGui.TableNextColumn();
            ImGui.Text(i.SlotName);
            ImGui.TableNextColumn();
            ImGui.Text(i.LevelEquip.ToString());
            foreach (var (_, value) in extra)
            {
                ImGui.TableNextColumn();
                ImGui.TextWrapped(value(i));
            }
        }
    }
}
