using System;
using Dalamud.Configuration;

namespace MarketBuddy;

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;
    public bool Enabled { get; set; } = true;
}
