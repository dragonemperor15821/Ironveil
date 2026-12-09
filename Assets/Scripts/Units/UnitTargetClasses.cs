using System.Collections.Generic;

/// <summary>
/// Central ground-target classification of every troop (Row 7 tank destroyers, 2026-12-08): which
/// <see cref="GroundTargetClass"/> flags a unit carries as a TARGET, for weapons with an effective / other damage split
/// (<see cref="UnitDefinition.effectiveAgainstClasses"/>). Kept in one table, keyed by the stable unit id, so the existing
/// troop definitions are not edited and the rule is in one reviewable place.
///
/// The classification follows the menu's own weight classes (Row 3 Light, Row 4 Medium, Row 5 Heavy), with:
///   - the super-heavy vehicles (Maus, T28) as SuperHeavyTank; the T28 casemate assault vehicle also FortifiedVehicle;
///   - armoured self-propelled guns and the tank destroyers as ArmouredVehicle;
///   - unarmoured vehicles (Breda 501 gun carrier, Katyusha truck) with no class.
/// Decided without a user specification (reported for confirmation). Unknown units have NO class (fail safe: they take
/// the "other" firepower); every catalog unit must have an entry (UnitTargetClassesTests).
/// </summary>
public static class UnitTargetClasses
{
    private static readonly Dictionary<string, GroundTargetClass> ByUnitId = new Dictionary<string, GroundTargetClass>
    {
        // Row 3 "Light"
        { "pzkpfw35t", GroundTargetClass.LightTank },
        { "bt7", GroundTargetClass.LightTank },
        { "t70", GroundTargetClass.LightTank },
        { "tetrarch", GroundTargetClass.LightTank },
        { "breda501", GroundTargetClass.None },
        // Row 4 "Medium" (anti-air tanks on medium-tank hulls)
        { "wirbelwind", GroundTargetClass.MediumTank },
        { "ostwind", GroundTargetClass.MediumTank },
        { "type98aa", GroundTargetClass.MediumTank },
        // Row 5 "Heavy"
        { "kingtiger", GroundTargetClass.HeavyTank },
        { "tiger1", GroundTargetClass.HeavyTank },
        { "churchill4", GroundTargetClass.HeavyTank },
        { "maus", GroundTargetClass.SuperHeavyTank },
        { "t28", GroundTargetClass.SuperHeavyTank | GroundTargetClass.FortifiedVehicle },
        // Row 6 "Artillery"
        { "karlgeraet", GroundTargetClass.ArmouredVehicle },
        { "katyusha", GroundTargetClass.None },
        { "m7priest", GroundTargetClass.ArmouredVehicle },
        { "gpf194", GroundTargetClass.ArmouredVehicle },
        { "wespe", GroundTargetClass.ArmouredVehicle },
        // Row 7 "Tank Destroyer"
        { "m18hellcat", GroundTargetClass.ArmouredVehicle },
        { "m10wolverine", GroundTargetClass.ArmouredVehicle },
        { "jagdpanzer4", GroundTargetClass.ArmouredVehicle },
        { "jagdtiger", GroundTargetClass.ArmouredVehicle },
        // Row 8 "Special" (2026-12-08): the unarmoured Conquest Truck has no class; the tracked ammunition carriers are
        // armoured vehicles; the four multipurpose tanks are medium tanks (their role is "multipurpose medium tank").
        { "conquesttruck", GroundTargetClass.None },
        { "ammosupporttank", GroundTargetClass.ArmouredVehicle },
        { "karlammotank", GroundTargetClass.ArmouredVehicle },
        { "m3lee", GroundTargetClass.MediumTank },
        { "panzer4", GroundTargetClass.MediumTank },
        { "m4sherman", GroundTargetClass.MediumTank },
        { "comet", GroundTargetClass.MediumTank },
        // Row 4 "Medium" Anti-Rail / Anti-Boat vehicles (2026-12-09): armoured car, armoured half-track, amphibious tracked
        // vehicle and tracked self-propelled gun are all armoured vehicles AS TARGETS (decided without a specification).
        { "sdkfz234pak", GroundTargetClass.ArmouredVehicle },
        { "panzerwerfer42", GroundTargetClass.ArmouredVehicle },
        { "lvta4", GroundTargetClass.ArmouredVehicle },
        { "m40gmc", GroundTargetClass.ArmouredVehicle },
    };

    /// <summary>The target classes of <paramref name="unit"/> (None for an unknown or null unit).</summary>
    public static GroundTargetClass Of(UnitDefinition unit) =>
        unit != null && unit.unitId != null && ByUnitId.TryGetValue(unit.unitId, out GroundTargetClass c) ? c : GroundTargetClass.None;

    /// <summary>True when <paramref name="unitId"/> has an explicit entry (None is an explicit entry).</summary>
    public static bool IsClassified(string unitId) => unitId != null && ByUnitId.ContainsKey(unitId);
}
