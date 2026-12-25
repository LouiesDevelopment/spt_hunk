using System.Collections.Generic;
using BepInEx;
using Mono.Cecil;
using MoreBotsAPI;

namespace HunkBoss.Prepatch;

public static class HunkTypePatch
{
    public static IEnumerable<string> TargetDLLs { get; } = new[] { "Assembly-CSharp.dll" };

    public const int Boss = 961052;
    public const int Guard = 961053;

    public static void Patch(ref AssemblyDefinition assembly)
    {
        Register(assembly, Boss, "bossHunk", "HUNK", true);
        Register(assembly, Guard, "followerHunk", "USS", false);
        CustomWildSpawnTypeManager.AddSuitableGroup(new List<int> { Boss, Guard });
    }

    private static void Register(AssemblyDefinition assembly, int value, string name, string label, bool isBoss)
    {
        const int raiderBrain = 9; // pmcBot
        var type = new CustomWildSpawnType(value, name, label, raiderBrain, isBoss, !isBoss, false);
        type.SetCountAsBossForStatistics(isBoss);
        type.SetShouldUseFenceNoBossAttack(false, false);
        type.SetExcludedDifficulties(new List<int> { 0, 2, 3 });
        type.SetSAINSettings(new SAINSettings(type.WildSpawnTypeValue)
        {
            Name = label,
            Description = "Umbrella Security Service.",
            Section = label,
            BaseBrain = "PMC",
            BrainsToApply = new List<string> { "PMC" },
        });
        CustomWildSpawnTypeManager.RegisterWildSpawnType(type, assembly);
    }
}

[BepInDependency("com.morebotsapiprepatch.tacticaltoaster", BepInDependency.DependencyFlags.HardDependency)]
[BepInPlugin("com.louies.hunkboss", "HUNK Boss", "1.0.0")]
public sealed class Plugin : BaseUnityPlugin { }
