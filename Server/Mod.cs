using System.Reflection;
using System.Text.Json;
using MoreBotsServer;
using MoreBotsServer.Interop;
using MoreBotsServer.Models;
using MoreBotsServer.Services;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Spt.Mod;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.Generators.Bot;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Spt.Bots;
using Range = SemanticVersioning.Range;
using Path = System.IO.Path;

namespace HunkBoss.Server;

public record ModMetadata : IModMetadata
{
    public string ModGuid { get; init; } = "com.louies.hunkboss";
    public string Name { get; init; } = "HUNK Boss";
    public string Author { get; init; } = "Louies Development";
    public List<string>? Contributors { get; init; } = [];
    public SemanticVersioning.Version Version { get; init; } = new(1, 0, 0);
    public Range SptVersion { get; init; } = new("~4.1.6");
    public List<string>? Incompatibilities { get; init; }
    public Dictionary<string, Range>? ModDependencies { get; init; } = new()
    {
        { "com.morebotsapi.tacticaltoaster", new Range("~2.1.1") },
        { "me.sol.sain", new Range("~4.5.0") },
        { "com.wtt.contentbackport", new Range("~2.0.4") },
        { "com.crackbone.artem-wtt", new Range(">=0.0.1") }
    };
    public string? Url { get; init; }
    public string License { get; init; } = "MIT";
    public bool HasPrepatcher { get; init; } = false;
}

public record HunkConfig(int guards, Dictionary<string, double> spawns);

[Injectable(TypePriority = OnLoadOrder.Preload + 2)]
public sealed class HunkSain(SainInteropRegistration sain) : IOnLoad
{
    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        foreach (var (id, key, name) in new[] { (961052, "bossHunk", "HUNK"), (961053, "followerHunk", "USS") })
        {
            sain.RegisterBotType(new MoreBotsSainBotTypeRegistration
            {
                WildSpawnType = id,
                BotDbKey = key,
                Name = name,
                Section = name,
                DifficultyModifier = 1.0f,
                BrainsToApply = ["PMC"],
                LayersToRemove = ["Request", "PmcBear", "PmcUsec", "StationaryWS"]
            });
        }
        return Task.CompletedTask;
    }
}

[Injectable(InjectionType = InjectionType.Singleton, TypePriority = MoreBotsServer.MoreBotsLoadOrder.LoadBots)]
public sealed class HunkLoad(MoreBotsAPI moreBots, MoreBotsCustomBotTypeService types, LocaleTable localeTable) : IOnLoad
{
    public async Task OnLoadAsync(CancellationToken cancellationToken)
    {
        await moreBots.LoadBots(Assembly.GetExecutingAssembly());
        types.AddCustomWildSpawnTypeNames(new Dictionary<int, string>
        {
            { 961052, "bossHunk" },
            { 961053, "followerHunk" }
        });

        foreach (var lazyLocale in localeTable.Global.Values)
        {
            lazyLocale.AddTransformer(data =>
            {
                if (data != null)
                {
                    data["ScavRole/HUNK"] = "HUNK";
                    data["ScavRole/USS"] = "USS";
                }
                return data;
            });
        }
    }
}

[Injectable(InjectionType = InjectionType.Singleton, TypePriority = OnLoadOrder.PostLoad + 100)]
public sealed class HunkSetup(
    BotTable bots,
    TemplateTable templates,
    LocaleTable locales,
    LocationTable locations,
    ISptLogger<HunkSetup> logger) : IOnLoad
{
    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        if (!bots.Types.TryGetValue("bosshunk", out var boss) || boss is null
            || !bots.Types.TryGetValue("followerhunk", out var guard) || guard is null)
        {
            logger.Error("[HUNK] Bot files did not load, no spawns added.");
            return Task.CompletedTask;
        }

        foreach (var (who, bot) in new[] { ("HUNK", boss), ("Guard", guard) })
        {
            CheckWeapons(who, bot.BotInventory);
            AddCarrier(who, bot.BotInventory);
            foreach (var slot in new[] { EquipmentSlots.Headwear, EquipmentSlots.FaceCover, EquipmentSlots.Backpack })
            {
                foreach (var id in bot.BotInventory.Equipment[slot].Keys)
                {
                    if (!templates.Items.ContainsKey(id))
                    {
                        logger.Error($"[HUNK] {who} {slot} {id} is not loaded. Is its mod installed?");
                    }
                }
            }
        }

        new PocketPatch().Enable();
        AddSpawns();
        return Task.CompletedTask;
    }

    private string Name(MongoId id) =>
        locales.Global["en"].Value!.TryGetValue($"{id} Name", out var n) ? n : id.ToString();

    private void CheckWeapons(string who, BotTypeInventory inventory)
    {
        var weapons = inventory.Equipment[EquipmentSlots.FirstPrimaryWeapon];
        foreach (var id in weapons.Keys.ToList())
        {
            var parts = new List<MongoId> { id };
            for (var i = 0; i < parts.Count; i++)
            {
                if (inventory.Mods.TryGetValue(parts[i], out var slots))
                {
                    parts.AddRange(slots.Values.SelectMany(v => v));
                }
            }

            var missing = parts.Where(p => !templates.Items.ContainsKey(p)).Distinct().ToList();
            if (missing.Count > 0)
            {
                weapons.Remove(id);
                logger.Error($"[HUNK] {who} weapon {Name(id)} removed, parts not loaded: {string.Join(", ", missing)}");
                continue;
            }

            var props = templates.Items[id].Properties!;
            var caliber = props.AmmoCaliber ?? "";
            if (!inventory.Ammo.ContainsKey(caliber) && props.DefAmmo.HasValue)
            {
                inventory.Ammo[caliber] = new Dictionary<MongoId, double> { { props.DefAmmo.Value, 1 } };
            }
            logger.Info($"[HUNK] {who} weapon OK: {Name(id)} ({caliber})");
        }
    }

    private const string Carrier = "6a7b45c3400bf8420f0e06fe";

    private void AddCarrier(string who, BotTypeInventory inventory)
    {
        if (!templates.Items.TryGetValue(new MongoId(Carrier), out var item))
        {
            logger.Error($"[HUNK] {who}: PLATEminus carrier is not loaded. Is WTT-ContentBackport installed?");
            return;
        }

        var slot = item.Properties?.Grids?.Any() == true ? EquipmentSlots.TacticalVest : EquipmentSlots.ArmorVest;
        inventory.Equipment[slot] = new Dictionary<MongoId, double> { { item.Id, 1 } };

        var mods = new Dictionary<string, HashSet<MongoId>>();
        foreach (var s in item.Properties?.Slots ?? [])
        {
            var filter = s.Properties?.Filters?.FirstOrDefault();
            if (s.Name is null || filter?.Filter is null || filter.Filter.Count == 0) continue;
            mods[s.Name] = [filter.Plate ?? filter.Filter.First()];
        }
        if (mods.Count > 0) inventory.Mods[item.Id] = mods;
        logger.Info($"[HUNK] {who} {slot}: {Name(item.Id)} ({item.Id})");
    }

    private void AddSpawns()
    {
        var folder = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location)!;
        var config = JsonSerializer.Deserialize<HunkConfig>(
            File.ReadAllText(Path.Combine(folder, "db", "spawns.json")))!;

        foreach (var (map, chance) in config.spawns)
        {
            var location = locations.GetLocation(map)?.Base;
            var zones = string.Join(",", (location?.OpenZones ?? "")
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(z => !z.Contains("snipe", StringComparison.OrdinalIgnoreCase)));

            if (location?.BossLocationSpawn is null || zones.Length == 0)
            {
                logger.Warning($"[HUNK] No spawn zones for '{map}', skipped.");
                continue;
            }

            location.BossLocationSpawn.Add(new BossLocationSpawn
            {
                SptId = "louies-hunk",
                BossName = "bossHunk",
                BossChance = chance,
                BossDifficulty = "normal",
                BossEscortAmount = config.guards.ToString(),
                BossEscortDifficulty = "normal",
                BossEscortType = "followerHunk",
                BossZone = zones,
                IsBossPlayer = false,
                IsRandomTimeSpawn = false,
                Time = -1,
                Delay = 0,
                TriggerId = "",
                TriggerName = "",
                Supports = null!,
                ForceSpawn = false,
                IgnoreMaxBots = true,
                SpawnMode = ["regular", "pve"]
            });
            logger.Info($"[HUNK] {map}: {chance}% with {config.guards} guards.");
        }
    }
}

public sealed class PocketPatch : AbstractPatch
{
    private static readonly (string Tpl, int Pocket, int Y, bool Rotated)[] Hunk =
    [
        ("5c052f6886f7746b1e3db148", 1, 0, true),
        ("60098ad7c2240c0fe85c570a", 1, 2, false),
        ("5c12613b86f7743bbe2c3f76", 2, 0, true),
        ("5e8488fa988a8701445df1e4", 2, 2, false),
        ("590c645c86f77412b01304d9", 3, 0, false),
        ("5755383e24597772cb798966", 3, 2, false),
        ("5751a89d24597722aa0e8db0", 4, 0, false),
        ("590c621186f774138d11ea29", 4, 1, false),
        ("5c94bbff86f7747ee735c08f", 4, 2, false),
    ];

    private static readonly (string Tpl, int Pocket, int Y, bool Rotated)[] Guard =
    [
        ("5751a25924597722c463c472", 1, 0, false),
        ("5e8488fa988a8701445df1e4", 1, 1, false),
        ("544fb37f4bdc2dee738b4567", 2, 0, false),
        ("5755356824597772cb798962", 2, 1, false),
        ("590c621186f774138d11ea29", 3, 0, false),
        ("59f32c3b86f77472a31742f0", 3, 1, false),
        ("590c651286f7741e566b6461", 4, 0, false)
    ];

    public PocketPatch() : base(nameof(PocketPatch)) { }

    protected override MethodBase? GetTargetMethod() =>
        typeof(BotInventoryGenerator).GetMethod(nameof(BotInventoryGenerator.GenerateInventory));

    [PatchPostfix]
    private static void Postfix(BotGenerationDetails botGenerationDetails, BotBaseInventory __result)
    {
        var role = botGenerationDetails.RoleLowercase;
        var layout = role == "bosshunk" ? Hunk : role == "followerhunk" ? Guard : null;
        var items = __result.Items;
        var pockets = items?.FirstOrDefault(i => i.SlotId == "Pockets");
        if (layout is null || items is null || pockets is null) return;

        var parent = pockets.Id.ToString();
        var old = items.Where(i => i.ParentId == parent).Select(i => i.Id.ToString()).ToHashSet();
        while (items.Any(i => i.ParentId != null && old.Contains(i.ParentId) && old.Add(i.Id.ToString()))) { }
        items.RemoveAll(i => old.Contains(i.Id.ToString()));

        foreach (var (tpl, pocket, y, rotated) in layout)
        {
            var item = new Item
            {
                Id = new MongoId(),
                Template = new MongoId(tpl),
                ParentId = parent,
                SlotId = $"pocket{pocket}",
                Location = new ItemLocation
                {
                    X = 0,
                    Y = y,
                    R = rotated ? ItemRotation.Vertical : ItemRotation.Horizontal
                }
            };

            if (tpl == "59f32c3b86f77472a31742f0")
            {
                item.Upd = new Upd
                {
                    Dogtag = new UpdDogtag
                    {
                        AccountId = new MongoId().ToString(),
                        ProfileId = new MongoId().ToString(),
                        Nickname = "USS Operative",
                        Side = DogtagSide.Usec,
                        Level = 40,
                        Time = DateTime.UtcNow.ToString("o"),
                        Status = "Killed by",
                        KillerAccountId = "",
                        KillerProfileId = "",
                        KillerName = "",
                        WeaponName = ""
                    }
                };
            }

            items.Add(item);
        }
    }
}
