using System;
using Dalamud.Configuration;

namespace DresserTidy;

[Serializable]
public class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 2;

    /// <summary>Never tick items that are used on a glamour plate when using "select all".</summary>
    public bool ProtectPlateItems { get; set; } = true;

    /// <summary>Delay between individual restores, in milliseconds.</summary>
    public int RestoreDelayMs { get; set; } = 800;

    /// <summary>Keep pieces the armoire accepts out of outfits (they belong in the armoire).</summary>
    public bool OutfitsSkipArmoireItems { get; set; } = true;

    /// <summary>Keep gearset pieces and anything you're wearing out of outfits.</summary>
    public bool OutfitsSkipGearsetItems { get; set; } = true;

    /// <summary>When making outfits, click Store as Glamour, tick "store as outfit glamour" and Yes for you.</summary>
    public bool AutoConfirmOutfits { get; set; } = true;

    public void Save() => Plugin.PluginInterface.SavePluginConfig(this);
}
