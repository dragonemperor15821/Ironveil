using System.Collections.Generic;

/// <summary>
/// Short troop names for the group labels above formations ("WESPE", "GPF", "PANZER IV"). Keyed by
/// <see cref="UnitDefinition.unitId"/>; a troop missing from the table uses its upper-case display name, so a new
/// troop never shows a wrong or random name. Labels never show the player's name or a generated callsign.
/// </summary>
public static class TroopShortNames
{
    private static readonly Dictionary<string, string> Short = new Dictionary<string, string>
    {
        // Aircraft (hangar menu)
        { "a20", "A-20" },
        { "b29", "B-29" },
        { "b7a", "B7A" },
        { "ho229", "HO 229" },
        { "il2", "IL-2" },
        { "me109", "ME 109" },
        { "me262", "ME 262" },
        { "p38", "P-38" },
        { "p47", "P-47" },
        { "typhoon", "TYPHOON" },
        // Troops
        { "ammosupporttank", "AMMO TANK" },
        { "breda501", "BREDA 501" },
        { "bt7", "BT-7" },
        { "churchill4", "CHURCHILL" },
        { "comet", "COMET" },
        { "conquesttruck", "CONQUEST" },
        { "gpf194", "GPF" },
        { "jagdpanzer4", "JAGDPANZER IV" },
        { "jagdtiger", "JAGDTIGER" },
        { "karlammotank", "KARL AMMO" },
        { "karlgeraet", "KARL-GERÄT" },
        { "katyusha", "KATYUSHA" },
        { "kingtiger", "KING TIGER" },
        { "lvta4", "LVT(A)-4" },
        { "m10wolverine", "M10" },
        { "m18hellcat", "M18" },
        { "m3lee", "M3 LEE" },
        { "m40gmc", "M40 GMC" },
        { "m4sherman", "SHERMAN" },
        { "m7priest", "M7 PRIEST" },
        { "maus", "MAUS" },
        { "ostwind", "OSTWIND" },
        { "panzer4", "PANZER IV" },
        { "panzerwerfer42", "PANZERWERFER" },
        { "pzkpfw35t", "PANZER 35(t)" },
        { "sdkfz234pak", "SD.KFZ. 234/4" },
        { "t28", "T28" },
        { "t70", "T-70" },
        { "tetrarch", "TETRARCH" },
        { "tiger1", "TIGER I" },
        { "type98aa", "TYPE 98 AA" },
        { "wespe", "WESPE" },
        { "wirbelwind", "WIRBELWIND" },
    };

    /// <summary>True when the troop has an explicit entry (tests check every troop definition has one).</summary>
    public static bool HasEntry(UnitDefinition def) => def != null && def.unitId != null && Short.ContainsKey(def.unitId);

    /// <summary>The troop's short label name; its upper-case display name when it has no entry.</summary>
    public static string Of(UnitDefinition def)
    {
        if (def == null) return "TROOPS";
        if (def.unitId != null && Short.TryGetValue(def.unitId, out string s)) return s;
        return string.IsNullOrEmpty(def.displayName) ? "TROOPS" : def.displayName.ToUpperInvariant();
    }
}
