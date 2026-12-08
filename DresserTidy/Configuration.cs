using System;
using Dalamud.Configuration;

namespace DresserTidy;

[Serializable]
public class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    /// <summary>Never tick items that are used on a glamour plate when using "select all".</summary>
    public bool ProtectPlateItems { get; set; } = true;

    /// <summary>Delay between individual restores, in milliseconds.</summary>
    public int RestoreDelayMs { get; set; } = 400;

    public void Save() => Plugin.PluginInterface.SavePluginConfig(this);
}
