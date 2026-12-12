using BotControllerApi;
using CounterStrikeSharp.API.Core;

namespace CsScenario;

internal static class ScenarioReplayLoadout
{
    private const gear_slot_t Primary = gear_slot_t.GEAR_SLOT_RIFLE;
    private const gear_slot_t Pistol = gear_slot_t.GEAR_SLOT_PISTOL;
    private const gear_slot_t Knife = gear_slot_t.GEAR_SLOT_KNIFE;
    private const gear_slot_t Grenade = gear_slot_t.GEAR_SLOT_GRENADES;
    private const string ManualLoadout = "Use .sc replay <id> <recording> <weapon|none> to choose the weapon manually.";

    // CS2 item definitions used by BotController v0.9.2, matching BotReplay's firearm list.
    private static readonly Dictionary<int, (string Name, gear_slot_t Slot)> Weapons = new()
    {
        [1] = ("weapon_deagle", Pistol),
        [2] = ("weapon_elite", Pistol),
        [3] = ("weapon_fiveseven", Pistol),
        [4] = ("weapon_glock", Pistol),
        [7] = ("weapon_ak47", Primary),
        [8] = ("weapon_aug", Primary),
        [9] = ("weapon_awp", Primary),
        [10] = ("weapon_famas", Primary),
        [11] = ("weapon_g3sg1", Primary),
        [13] = ("weapon_galilar", Primary),
        [14] = ("weapon_m249", Primary),
        [16] = ("weapon_m4a1", Primary),
        [17] = ("weapon_mac10", Primary),
        [19] = ("weapon_p90", Primary),
        [23] = ("weapon_mp5sd", Primary),
        [24] = ("weapon_ump45", Primary),
        [25] = ("weapon_xm1014", Primary),
        [26] = ("weapon_bizon", Primary),
        [27] = ("weapon_mag7", Primary),
        [28] = ("weapon_negev", Primary),
        [29] = ("weapon_sawedoff", Primary),
        [30] = ("weapon_tec9", Pistol),
        [31] = ("weapon_taser", Knife),
        [32] = ("weapon_hkp2000", Pistol),
        [33] = ("weapon_mp7", Primary),
        [34] = ("weapon_mp9", Primary),
        [35] = ("weapon_nova", Primary),
        [36] = ("weapon_p250", Pistol),
        [38] = ("weapon_scar20", Primary),
        [39] = ("weapon_sg556", Primary),
        [40] = ("weapon_ssg08", Primary),
        [60] = ("weapon_m4a1_silencer", Primary),
        [61] = ("weapon_usp_silencer", Pistol),
        [63] = ("weapon_cz75a", Pistol),
        [64] = ("weapon_revolver", Pistol)
    };

    internal static bool IsFirearm(int definition) =>
        Weapons.TryGetValue(definition, out var item) && item.Slot is Primary or Pistol;

    // The ordinary switch export takes an exact definition. Match the replay
    // selector's cross-team fire grenade handling and keep manual firearm overrides.
    internal static int InitialDefinition(int recorded, bool terrorist, int? manual = null)
    {
        if (recorded is 46 or 48) return terrorist ? 46 : 48;
        if (manual.HasValue && ScenarioTrack.ReplayEquipmentName(recorded, terrorist) == null)
            return manual.Value;
        return recorded;
    }

    internal static string[] ForTrack(ScenarioTrack track, bool terrorist)
    {
        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var slots = new Dictionary<gear_slot_t, string>();
        foreach (var definition in track.RecordedWeaponDefinitions().Where(definition => definition > 0).Distinct())
        {
            if (!Weapons.TryGetValue(definition, out var item))
            {
                var equipment = ScenarioTrack.ReplayEquipmentName(definition, terrorist) ??
                    throw new InvalidDataException($"The recording uses an unsupported item ({definition}). {ManualLoadout}");
                item = (equipment, definition == BotController.KnifeDef ? Knife : Grenade);
            }
            var (name, slot) = item;
            if (!seen.Add(name)) continue;
            // BotController resolves one item per non-grenade slot, including the shared knife and Zeus slot.
            if (slot != Grenade && !slots.TryAdd(slot, name))
                throw new InvalidDataException($"BotController uses one item per gear slot. This take uses {slots[slot]} and {name} in the same gear slot. {ManualLoadout}");
            names.Add(name);
        }
        return names.ToArray();
    }
}
