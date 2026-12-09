# Dresser Tidy

A Dalamud plugin for a glamour dresser that's nearly full. It looks at everything in your dresser and sorts out what's wasting space, then restores the items you tick so you can sell, discard or store them elsewhere.

## Install

Add the plugin repository once, then install from the plugin list (you get updates automatically):

1. In game, type `/xlsettings` and open the **Experimental** tab.
2. Under **Custom Plugin Repositories**, paste
   `https://raw.githubusercontent.com/benwhale/dalamud-plugins/main/repo.json`,
   tick **Enabled**, click **+**, then **Save and Close**.
3. Type `/xlplugins`, search for **Dresser Tidy** and click **Install**.

## Using it

1. Go to an inn room and open the glamour dresser.
2. Open **Edit Glamour Plates** once so the plugin can see your plates, then close it.
3. Type `/dressertidy`.

The top line shows how full your dresser is and how many slots your ticks would free. Ticks are shared across tabs, so you can tick things on several tabs and restore them all at once with **Restore N ticked**.

Restoring uses the game's own **Restore Item**. It's free and puts items in your bags or Armoury Chest. Each item has to arrive in your inventory before the next one starts, then there's a short pause (**Pause (ms)**, default 800). If the game refuses one, the plugin waits and tries again a few times. Anything still refused is skipped: it stays ticked, its name turns orange, and its **Notes** say why. The run stops if you close the dresser.

Items used on a glamour plate are shown in green. With the default settings, **Tick all** skips them.

## The tabs

| Tab | What it finds |
|---|---|
| **Not on a plate** | Dresser items that none of your 20 glamour plates use. |
| **Outfits** | Loose items that belong to an outfit glamour, and how many slots you'd save by condensing them. If the outfit is already stored, it says so: use **Add Missing Outfit Gear** in the dresser. Otherwise restore the pieces and store them again with the dresser's **Outfit Glamour** button, which costs one prism per piece. |
| **Outfits: make them** | **Make all outfits** works through your outfits one at a time. It takes that outfit's loose pieces out of the dresser, then opens the game's own **Outfit Glamour** window and selects every piece you have, from your bags or Armoury Chest. Gearset copies are never picked, and all the picked pieces are the same quality. The game only selects one piece by itself; this is the same idea as HaselTweaks' auto-fill. By default it then clicks **Store as Glamour**, ticks **store as outfit glamour** in the confirmation, and presses **Yes** for you. That's when the prisms are spent. If any of those steps doesn't happen as expected, it stops and waits for you to click instead. You can turn the clicking off in the confirmation and do it yourself. Once the game confirms, the plugin moves to the next outfit. Button and checkbox IDs come from ECommons (MIT). Outfit pieces already sitting in your bags or Armoury Chest count too. By default, two kinds of piece are kept out of outfits: anything the armoire accepts (it belongs in the armoire), and anything in a gearset or that you're wearing. Each outfit lists what it left out and why, and there's a checkbox for each rule at the top of the Outfits tab if you want to turn one off. The rules apply everywhere: which pieces are taken out of the dresser, which piece the window opens with, and what gets selected. When adding to an outfit you've already stored, pieces the outfit already has are never selected, so you don't pay a prism for them. Before clicking **Store as Glamour**, the plugin checks the selection again and deselects anything the game picked that breaks a rule. If it can't fix it, it waits for you rather than storing. If you close the Outfit Glamour window without storing, the run stops so nothing more is taken out. A confirmation up front shows the prism cost, slots freed, and how many pieces are dyed (outfits don't keep dyes) or on a plate. |
| **Missing pieces** | Outfit glamours in your dresser that are missing pieces, closest to complete first. For each missing piece it shows how to get it: crafted (which crafter and level), sold by an NPC (price), exchanged for currency or items (tomestones, seals, MGP, gemstones…), or on the market board. **Garland Tools** and **Teamcraft** buttons cover everything else (drops, quests, achievements). If you already have a missing piece in your bags or loose in the dresser, it's marked in green so you can add it from the Outfits tab. |
| **Lookalikes** | Items with the same model that look identical: NQ and HQ copies, re-releases, recolours. One per group is marked **Keep**: whichever is on a plate, then the one with the most dye channels, then the lowest level (it can glamour onto more gear). **Tick all extras** ticks the others. |
| **Rebuyable** | Items an NPC sells for gil, sorted by price, so you can buy them back later. Some shops need a quest or achievement first. |
| **Can't wear** | Gear locked to a race or gender your character isn't. |
| **Armoire** | Items the armoire accepts. The armoire is free and unlimited, and its items can still go on plates. Restore them here, then store them with [Sort Armoury Chest](https://github.com/benwhale/sort-armoury-chest) or the armoire window. Open the armoire once per session so items already in it are filtered out. |

Each row's **Notes** column also shows the other tabs the item appears on, so you can tell when something is, say, both rebuyable and not on a plate.

## What it doesn't do

- **Discard or sell anything.** Restored items go to your bags, and what happens next is up to you.
- **Restore outfit glamours.** The dresser's own menu lets you pick which pieces to take out.

## Building it yourself

Requires the .NET 10 SDK and Dalamud API 15.

```
cd DresserTidy
dotnet build -c Release
```

Then in game, open `/xlsettings` → **Experimental** → **Dev Plugin Locations**, add the full path to `DresserTidy\bin\Release\DresserTidy.dll`, and enable the plugin under `/xlplugins` → **Dev Tools**.

## Not tested in game yet

It compiles against Dalamud 15.0.4.2, but nothing has been tried in game yet. Start by reading the tabs without restoring anything, then try restoring a couple of items. Check `/xllog` if anything looks off.

## Releasing a new version

On GitHub, go to **Releases → Draft a new release**, type a new tag like `v1.2.3` (choose "Create new tag on publish"), click **Generate release notes**, then **Publish release**. (Or from a terminal: `gh release create v1.2.3 --generate-notes`.) The **Release** Action builds the plugin with that version and attaches `latest.zip` to the release, and the plugin repository picks it up within about 30 minutes.

## Disclaimer

Third-party tools are against the FFXIV Terms of Service. Use at your own risk.
