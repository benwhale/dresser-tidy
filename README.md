<img align="left" src="images/icon.png" width="80" height="80" alt="Dresser Tidy icon"/>

# Dresser Tidy

Find what's wasting space in your glamour dresser, and tidy it up.
<br clear="left"/>

A Dalamud plugin for a glamour dresser that's nearly full. It looks at everything in your dresser and sorts out what's wasting space, then restores the items you tick so you can sell, discard or store them elsewhere.

## Install

This plugin isn't on the official Dalamud plugin list. It's available from [benwhale's plugin repository](https://github.com/benwhale/dalamud-plugins): add that to Dalamud once, and after that this plugin installs and updates like any other.

You need [XIVLauncher](https://goatcorp.github.io/) with Dalamud (in-game plugins) enabled.

1. In game, type `/xlsettings` and open the **Experimental** tab.
2. Scroll past **Dev Plugin Locations** to **Custom Plugin Repositories**. If there's a warning, read it and accept it.
3. Paste this URL into the empty box, click **+**, and make sure **Enabled** is ticked:
   ```
   https://raw.githubusercontent.com/benwhale/dalamud-plugins/main/repo.json
   ```
4. Click **Save and Close**.
5. Type `/xlplugins`, search for **Dresser Tidy** and click **Install**.

Adding the repository doesn't install anything by itself; it just makes the plugins available.

## Using it

1. Go to an inn room and open the glamour dresser.
2. Open **Edit Glamour Plates** once so the plugin can see your plates, then close it.
3. Type `/dressertidy`.

The top line shows how full your dresser is and how many slots your ticks would free. Ticks are shared across tabs, so you can tick things on several tabs and restore them all at once with **Restore N ticked**.

Restoring uses the game's own **Restore Item**. It's free and puts items in your bags or Armoury Chest. Each item has to arrive in your inventory before the next one starts, then there's a short pause (**Pause (ms)**, around 800 ms by default). Pauses vary each time, with the occasional longer break, so a long run never has a machine-perfect rhythm. If the game refuses one, the plugin waits and tries again a few times. Anything still refused is skipped: it stays ticked, its name turns orange, and its **Notes** say why. The run stops if you close the dresser.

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

## Status

In regular use. Restoring, the tabs and making outfits have been tested in game. The newest additions (the Missing pieces tab, and skipping pieces an outfit already has) have had less use: check the Missing pieces tab against your dresser the first time.

## Support

This is a personal project shared with friends, as is. It isn't actively maintained, so issues and requests may go unanswered, and after a big game patch it may stop working until it's updated. If you do report a problem, include what you were doing and the plugin's lines from `/xllog` (type `DresserTidy` in its filter box).

## Disclaimer

Using any third-party plugin, including this one, is against the FINAL FANTASY XIV Terms of Service, and Square Enix has said that accounts using them can be suspended or banned. **You use this plugin at your own risk.**

This plugin doesn't only change what you see. When you ask it to, it acts for you: it takes items out of your glamour dresser and stores outfit glamours by clicking through the game's own windows (spending your glamour prisms when it stores an outfit). Those are the same moves you could make by hand, made at a person's pace, and it never acts on its own. But they are real actions sent to the game's servers.

To keep your risk low, don't show the plugin on stream or in screenshots, and don't talk about it in game or in public channels.

This plugin is provided "as is", without warranty of any kind. The author isn't responsible for anything that happens to your account, items or game as a result of using it.

## Legal

FINAL FANTASY is a registered trademark of Square Enix Holdings Co., Ltd. FINAL FANTASY XIV © SQUARE ENIX CO., LTD. All Rights Reserved. This project is not affiliated with or endorsed by Square Enix.

## For developers

### Building it yourself

Requires the .NET 10 SDK and Dalamud API 15.

```
cd DresserTidy
dotnet build -c Release
```

Then in game, open `/xlsettings` → **Experimental** → **Dev Plugin Locations**, add the full path to `DresserTidy\bin\Release\DresserTidy.dll`, and enable the plugin under `/xlplugins` → **Dev Tools**.

### Releasing a new version

Any of these builds the plugin, publishes a release with `latest.zip`, and the plugin repository picks it up within about 30 minutes:

- **Bump the version:** merge a change to `main` that raises `<Version>` in the `.csproj`. If that version hasn't been released yet, the **Release** Action releases it.
- **Run it by hand:** Actions → **Release** → **Run workflow**. Leave the version blank to release the `.csproj`'s version, or type one like `1.2.3`.
- **The classic way:** Releases → **Draft a new release**, type a new tag like `v1.2.3`, **Generate release notes**, then **Publish release**.

### Automatic rebuilds

The **Auto-rebuild** Action checks hourly (on a cheap Linux machine, starting the Windows build only when needed) whether stable Dalamud has moved to a new API version (that happens with big game patches). If it has, it switches the plugin to the matching SDK, builds it and, if it builds cleanly, publishes a new release on its own. If the build fails, nothing is published and it opens an issue with the errors (GitHub emails you about new issues). To test it without a real update, run it from the Actions tab with **pretend_built_for_api** set to an older version and **dry_run** ticked.
