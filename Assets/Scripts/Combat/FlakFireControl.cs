using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// FLAK FIRING (2026-12-11). Every base with a combat state (BaseCombatState.All: NPC / enemy bases and the player's
/// Home Base) fires its living Flaks at hostile GROUND troops, with the approved rules:
///
///   Eligible target   alive, domain Ground, hostile to the base owner (UnitCombatRules.IsHostile - alliances
///                     respected), inside the Flak band of the base (FlakLevelRanges via BaseFlakDefence.CanEngage:
///                     3D from the base centre; the minimum-range blind spot is kept), clear line of sight.
///   Line of sight     blocked by the oriented boxes of the base's non-Flak buildings (Flaks never block) and,
///                     separately, by terrain (GroundNavigation.TrySampleGround along the line).
///   Priority          troops ATTACKING this base (aiming at one of its Flaks, or damaged one in the last 5 s) first,
///                     then the nearest. A Flak keeps its target until death, band exit or line-of-sight loss; an
///                     attacker may replace a non-attacker, never another attacker. Several Flaks may share a target.
///   Overkill          projected HP = HP - this base's shells in flight at the troop. A Flak skips doomed troops when
///                     choosing; it releases its target only when that target is doomed AND another eligible troop
///                     exists (never returning to it); with no other target it holds fire on the doomed one.
///   Scan              every 0.25 s per base, staggered between bases. Fog never limits Flaks.
///   Aim / fire        FlakWeaponRig.AimAt (120 / 60 deg/s, 0.5 deg); one barrel per shot in turn (L1-L3 two,
///                     L4 three); every shot is a real projectile (CombatProjectiles, speed 40) whose damage is applied
///                     once, on impact. CombatReveal is notified on every shot (Jammer veto inside the concealment).
///
/// Values come only from <see cref="FlakWeaponSpec"/>. Ticked by UnitSystemDriver before the projectiles move.
/// </summary>
public static class FlakFireControl
{
    /// <summary>Firing on/off (tests of unrelated systems may switch it off; the game always runs with it on).</summary>
    public static bool Enabled = true;

    public static int Shots { get; private set; }
    public static int Scans { get; private set; }
    public static int LineOfSightChecks { get; private set; }
    public static int BlockedByBuildings { get; private set; }
    public static int BlockedByTerrain { get; private set; }
    /// <summary>Ready, aimed shots held because the held target was outside the band at the moment of launch.</summary>
    public static int HeldOutOfBand { get; private set; }
    /// <summary>Total real time spent in <see cref="Tick"/> (performance measurement).</summary>
    public static double TickMilliseconds { get; private set; }
    public static int Ticks { get; private set; }

    /// <summary>TEST SEAM ONLY: when set, only bases it accepts fire (isolated benchmarks). Null in the game.</summary>
    public static System.Func<BaseCombatState, bool> BaseFilterForTests;
    public static double DamageLaunched { get; private set; }
    public static double DamageApplied { get; private set; }

    private static readonly Dictionary<BaseCombatState, BaseFire> bases = new Dictionary<BaseCombatState, BaseFire>();
    private static readonly List<BaseCombatState> stale = new List<BaseCombatState>(8);
    private static int created;
    private static bool boxesDirty = true;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession() => Clear();

    static FlakFireControl() { BaseFlakDefence.Changed += _ => boxesDirty = true; }

    public static void Clear()
    {
        foreach (BaseFire f in bases.Values) f.Release();
        bases.Clear();
        created = 0;
        Shots = Scans = LineOfSightChecks = BlockedByBuildings = BlockedByTerrain = HeldOutOfBand = Ticks = 0;
        TickMilliseconds = 0d;
        DamageLaunched = DamageApplied = 0d;
        boxesDirty = true;
    }

    /// <summary>The fire state of a base (tests, debug); null when the base has none yet.</summary>
    public static BaseFire For(BaseCombatState s) => s != null && bases.TryGetValue(s, out BaseFire f) ? f : null;

    public static void Tick(float deltaSeconds)
    {
        if (!Enabled || !(deltaSeconds > 0f)) return;
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        TickBases(deltaSeconds);
        TickMilliseconds += (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        Ticks++;
    }


    /// <summary>What Flaks fire at: ground troops and aircraft.</summary>
    public static bool IsFlakTarget(GroundUnit u) =>
        u != null && u.IsAlive && u.Definition != null && (u.Definition.domain == UnitDomain.Ground || u.Definition.IsAirborne);

    // Living Flak targets (ground troops, aircraft) this tick, shared by every base (idle bases check it before doing any work).
    private static readonly List<GroundUnit> groundTroops = new List<GroundUnit>(128);

    private static void TickBases(float deltaSeconds)
    {
        groundTroops.Clear();
        IReadOnlyList<GroundUnit> units = UnitRegistry.All;
        for (int i = 0; i < units.Count; i++)
        {
            GroundUnit u = units[i];
            if (IsFlakTarget(u)) groundTroops.Add(u);
        }

        bool refreshBoxes = boxesDirty;
        boxesDirty = false;
        IReadOnlyList<BaseCombatState> all = BaseCombatState.All;
        for (int i = 0; i < all.Count; i++)
        {
            BaseCombatState s = all[i];
            if (s == null || s.Controller == null || !s.Controller.gameObject.activeInHierarchy) continue;
            if (BaseFilterForTests != null && !BaseFilterForTests(s)) continue;
            if (!bases.TryGetValue(s, out BaseFire f))
            {
                // Stagger: each new base starts its scan cycle at a different point of the 0.25 s period.
                f = new BaseFire(s, FlakWeaponSpec.ScanSeconds * ((created++ * 0.618034f) % 1f));
                bases[s] = f;
                f.Track(); // attack records start at once, not at the first (staggered) scan
            }

            if (refreshBoxes) f.InvalidateBoxes();
            f.Tick(deltaSeconds);
        }

        stale.Clear();
        foreach (KeyValuePair<BaseCombatState, BaseFire> kv in bases) if (kv.Key == null) stale.Add(kv.Key);
        foreach (BaseCombatState s in stale) { bases[s].Release(); bases.Remove(s); }
    }

    // ------------------------------------------------------------------ line of sight (public: tested separately)

    /// <summary>True when the oriented box of a drawn mesh of one of <paramref name="buildings"/> lies on the line.</summary>
    public static bool BuildingBlocks(Vector3 from, Vector3 to, IReadOnlyList<Renderer> buildings)
    {
        Vector3 v = to - from;
        float len = v.magnitude;
        if (len < 1e-4f || buildings == null) return false;
        var ray = new Ray(from, v / len);
        for (int i = 0; i < buildings.Count; i++)
        {
            Renderer r = buildings[i];
            if (r == null) continue;
            if (BaseClickTest.RayHitsOrientedBox(r.transform, r.localBounds, ray, out float d) && d > 0.02f && d < len - 0.05f) return true;
        }

        return false;
    }

    /// <summary>True when the terrain rises above the line between the two points (sampled every 0.4 units).</summary>
    public static bool TerrainBlocks(Vector3 from, Vector3 to)
    {
        Vector3 v = to - from;
        float len = v.magnitude;
        const float step = 0.4f, skipStart = 0.5f, skipEnd = 0.45f;
        for (float t = skipStart; t < len - skipEnd; t += step)
        {
            Vector3 p = from + v * (t / len);
            if (GroundNavigation.TrySampleGround(p, out float h, out _) && h > p.y + 0.02f) return true;
        }

        return false;
    }

    // ------------------------------------------------------------------ per base

    public sealed class Gun
    {
        public FlakHealth flak;
        public FlakWeaponRig rig;
        public GroundUnit target;
        public float cooldown;
        public bool aligned;
        public int shots;
        public readonly HashSet<GroundUnit> released = new HashSet<GroundUnit>();
        internal System.Action<FlakHealth, float, GroundUnit> onDamaged;
    }

    private struct Pending { public GroundUnit target; public float damage; public float expires; }

    private struct Candidate { public GroundUnit unit; public bool attacker; public float distance; }

    public sealed class BaseFire : IProjectileShooter
    {
        private readonly BaseCombatState state;
        private readonly List<Gun> guns = new List<Gun>(28);
        private readonly Dictionary<GroundUnit, float> lastHit = new Dictionary<GroundUnit, float>();
        private readonly Dictionary<CombatProjectile, Pending> inFlight = new Dictionary<CombatProjectile, Pending>();
        private readonly List<CombatProjectile> expired = new List<CombatProjectile>(8);
        private readonly List<GroundUnit> inBand = new List<GroundUnit>(64);
        private readonly List<Candidate> order = new List<Candidate>(64);
        private readonly List<Renderer> boxes = new List<Renderer>(64);
        private bool boxesValid;
        private float scanTimer, now;

        internal BaseFire(BaseCombatState s, float firstScan)
        {
            state = s;
            scanTimer = firstScan;
        }

        public IReadOnlyList<Gun> Guns => guns;
        public IReadOnlyList<Renderer> BuildingBoxes { get { EnsureBoxes(); return boxes; } }
        public int ShellsInFlight => inFlight.Count;

        internal void InvalidateBoxes() => boxesValid = false;

        internal void Release()
        {
            foreach (Gun g in guns) if (g.flak != null && g.onDamaged != null) g.flak.Damaged -= g.onDamaged;
            guns.Clear();
        }

        /// <summary>HP minus this base's damage in flight at the troop.</summary>
        public float ProjectedHealth(GroundUnit u)
        {
            if (u == null || u.Health == null) return 0f;
            float p = u.Health.CurrentHealth;
            foreach (Pending s in inFlight.Values) if (s.target == u) p -= s.damage;
            return p;
        }

        /// <summary>True for a troop attacking this base: aiming at one of its Flaks, or damaged one in the last 5 s.</summary>
        public bool IsAttacker(GroundUnit u)
        {
            if (u == null) return false;
            if (u.Weapon != null && u.Weapon.FlakTarget != null && u.Weapon.FlakTarget.Base == state.Controller) return true;
            return lastHit.TryGetValue(u, out float t) && now - t <= FlakWeaponSpec.AttackerWindowSeconds;
        }

        public bool HasLineOfSight(Gun g, GroundUnit u)
        {
            LineOfSightChecks++;
            Vector3 from = Origin(g), to = u.AimPoint;
            EnsureBoxes();
            if (BuildingBlocks(from, to, boxes)) { BlockedByBuildings++; return false; }
            if (TerrainBlocks(from, to)) { BlockedByTerrain++; return false; }
            return true;
        }

        private static Vector3 Origin(Gun g) =>
            g.rig != null && g.rig.MuzzleCount > 0 ? g.rig.Muzzle(0).position : g.flak.AimPoint;

        private BaseFlakDefence defence;
        private bool engaged;

        /// <summary>True when a hostile ground troop is within the band's outer edge (plus a margin) of the base centre.</summary>
        private bool HostileNear(BaseController b, float reach)
        {
            Vector3 c = b.transform.position;
            float r2 = reach * reach;
            for (int i = 0; i < groundTroops.Count; i++)
            {
                GroundUnit u = groundTroops[i];
                if (u == null) continue;
                Vector3 d = u.transform.position - c;
                if (d.sqrMagnitude <= r2 && UnitCombatRules.IsHostile(b.OwnerId, u.OwnerId)) return true;
            }

            return false;
        }

        internal void Tick(float dt)
        {
            now += dt;
            BaseController b = state.Controller;
            if (defence == null) defence = BaseConstruction.GetDefence(b);
            if (defence == null) return;

            // Shells that never reported back (target removed): dropped after their flight time plus a margin.
            expired.Clear();
            foreach (KeyValuePair<CombatProjectile, Pending> kv in inFlight) if (kv.Value.expires < now) expired.Add(kv.Key);
            foreach (CombatProjectile p in expired) inFlight.Remove(p);

            scanTimer -= dt;
            if (scanTimer <= 0f)
            {
                scanTimer += FlakWeaponSpec.ScanSeconds;
                if (scanTimer < 0f) scanTimer = FlakWeaponSpec.ScanSeconds;
                // Idle shortcut: with no target held, no shell in flight and no hostile troop within reach of the band,
                // a scan could find nothing; it is skipped (same result, no work).
                if (engaged || inFlight.Count > 0 || HostileNear(b, defence.RangeUnity.Maximum + 2f)) Scan(b, defence);
            }

            if (!engaged)
            {
                for (int i = 0; i < guns.Count; i++) if (guns[i].cooldown > 0f) guns[i].cooldown = Mathf.Max(0f, guns[i].cooldown - dt);
                return;
            }

            if (!FlakWeaponSpec.TryGetDamage(defence.FlakLevel, out float damage)) return;
            for (int i = 0; i < guns.Count; i++)
            {
                Gun g = guns[i];
                g.cooldown = Mathf.Max(0f, g.cooldown - dt);
                if (g.flak == null || !g.flak.CanBeAttacked || g.rig == null) { g.target = null; continue; }
                if (g.target == null || !g.target.IsAlive) { g.aligned = false; continue; }
                g.aligned = g.rig.AimAt(g.target.AimPoint, dt);
                if (g.target.Flight != null) g.rig.ShowAimAt(g.target.BodyPoint, dt);
                if (!g.aligned || g.cooldown > 0f || ProjectedHealth(g.target) <= 0f) continue; // hold fire on a doomed troop
                // Strict band (2026-12-11): the band is checked again at the moment of launch, on the same point the shell is
                // aimed at. A held target that moved out of the band since the last scan is NOT fired on (the gun keeps it
                // and fires again as soon as it is back inside); retention and target choice stay with the 0.25 s scans.
                if (!defence.CanEngage(g.target.AimPoint)) { HeldOutOfBand++; continue; }
                Fire(g, damage, defence.FlakLevel);
            }
        }

        private void Fire(Gun g, float damage, int level)
        {
            Transform m = g.rig.NextMuzzle(out Vector3 dir);
            if (m == null) return;
            WeaponVisualProfile profile = WeaponVisuals.Profile(WeaponVisualClass.FlakGun);
            profile.projectileSpeed = FlakWeaponSpec.ProjectileSpeed;
            CombatEffects.MuzzleFlash(m.position, dir, profile.muzzleFlashSize, profile.muzzleSmokeSize);
            CombatProjectile p = CombatProjectiles.LaunchAtUnit(m.position, g.target, damage, true, profile, null, this);
            if (p != null)
            {
                float flight = CombatProjectiles.FlightTime(m.position, g.target.BodyPoint, profile);
                inFlight[p] = new Pending { target = g.target, damage = damage, expires = now + flight + 1f };
            }

            g.cooldown = FlakWeaponSpec.ReloadFor(level);
            g.shots++;
            Shots++;
            DamageLaunched += damage;
            CombatReveal.NotifyFlakFired(g.flak);
        }

        public void OnProjectileHit(CombatProjectile projectile, float applied)
        {
            inFlight.Remove(projectile);
            DamageApplied += applied;
        }

        internal void Track() => SyncGuns();

        private void SyncGuns()
        {
            IReadOnlyList<FlakHealth> flaks = state.Flaks;
            for (int i = guns.Count - 1; i >= 0; i--)
            {
                Gun g = guns[i];
                bool keep = g.flak != null;
                if (keep)
                {
                    keep = false;
                    for (int k = 0; k < flaks.Count && !keep; k++) keep = ReferenceEquals(flaks[k], g.flak);
                }

                if (keep) continue;
                if (g.flak != null && g.onDamaged != null) g.flak.Damaged -= g.onDamaged;
                guns.RemoveAt(i);
            }

            for (int k = 0; k < flaks.Count; k++)
            {
                FlakHealth f = flaks[k];
                if (f == null) continue;
                bool known = false;
                for (int i = 0; i < guns.Count && !known; i++) known = ReferenceEquals(guns[i].flak, f);
                if (known) continue;
                var g = new Gun { flak = f, rig = f.GetComponentInChildren<FlakWeaponRig>(true) };
                g.onDamaged = (fh, amount, attacker) => { if (attacker != null) lastHit[attacker] = now; };
                f.Damaged += g.onDamaged;
                guns.Add(g);
            }
        }

        private void Scan(BaseController b, BaseFlakDefence defence)
        {
            Scans++;
            SyncGuns();
            if (guns.Count == 0) return;

            // Troops inside the band (cheap distance test first; line of sight only for the troop a Flak would pick).
            inBand.Clear();
            IReadOnlyList<GroundUnit> units = UnitRegistry.All;
            for (int i = 0; i < units.Count; i++)
            {
                GroundUnit u = units[i];
                if (!IsFlakTarget(u)) continue;
                if (!UnitCombatRules.IsHostile(b.OwnerId, u.OwnerId)) continue;
                if (!defence.CanEngage(u.AimPoint)) continue;
                if (!StealthDetection.CanTarget(b.OwnerId, u)) continue; // undetected stealth aircraft
                inBand.Add(u);
            }

            for (int i = 0; i < guns.Count; i++)
            {
                Gun g = guns[i];
                if (g.flak == null || !g.flak.CanBeAttacked || g.rig == null) { g.target = null; continue; }

                // Retention: kept until death, band exit or line-of-sight loss.
                if (g.target != null && (!g.target.IsAlive || !inBand.Contains(g.target) || !HasLineOfSight(g, g.target))) g.target = null;

                // Projected-HP release: only when doomed AND another eligible troop exists.
                if (g.target != null && ProjectedHealth(g.target) <= 0f)
                {
                    GroundUnit other = Pick(g, false);
                    if (other != null) { g.released.Add(g.target); g.target = other; }
                }

                // An attacker of this base may replace a non-attacker (never another attacker).
                if (g.target != null && !IsAttacker(g.target))
                {
                    GroundUnit attacker = Pick(g, true);
                    if (attacker != null) g.target = attacker;
                }

                if (g.target == null) g.target = Pick(g, false);
                if (g.target != null) CombatReveal.NotifyFlakEngaging(g.flak);
            }

            engaged = false;
            for (int i = 0; i < guns.Count && !engaged; i++) engaged = guns[i].target != null;

            // Forget attack records and released marks of troops that are gone.
            if (lastHit.Count > 0)
            {
                expiredUnits.Clear();
                foreach (KeyValuePair<GroundUnit, float> kv in lastHit) if (kv.Key == null || now - kv.Value > FlakWeaponSpec.AttackerWindowSeconds) expiredUnits.Add(kv.Key);
                foreach (GroundUnit u in expiredUnits) lastHit.Remove(u);
            }

            foreach (Gun g in guns) g.released.RemoveWhere(u => u == null || !u.IsAlive);
        }

        private readonly List<GroundUnit> expiredUnits = new List<GroundUnit>(8);

        /// <summary>Best eligible troop for <paramref name="g"/>: attackers first, then nearest; skips doomed and released.</summary>
        private GroundUnit Pick(Gun g, bool attackersOnly)
        {
            order.Clear();
            Vector3 at = g.flak.transform.position;
            for (int i = 0; i < inBand.Count; i++)
            {
                GroundUnit u = inBand[i];
                if (u == null || !u.IsAlive || ReferenceEquals(u, g.target) || g.released.Contains(u)) continue;
                bool attacker = IsAttacker(u);
                if (attackersOnly && !attacker) continue;
                if (ProjectedHealth(u) <= 0f) continue;
                order.Add(new Candidate { unit = u, attacker = attacker, distance = (u.transform.position - at).sqrMagnitude });
            }

            order.Sort((x, y) =>
            {
                if (x.attacker != y.attacker) return x.attacker ? -1 : 1;
                int c = x.distance.CompareTo(y.distance);
                return c != 0 ? c : x.unit.Serial.CompareTo(y.unit.Serial);
            });
            for (int i = 0; i < order.Count; i++) if (HasLineOfSight(g, order[i].unit)) return order[i].unit;
            return null;
        }

        private void EnsureBoxes()
        {
            if (boxesValid)
            {
                bool intact = true;
                for (int i = 0; i < boxes.Count && intact; i++) intact = boxes[i] != null;
                if (intact) return;
            }

            boxes.Clear();
            BaseController b = state.Controller;
            if (b != null)
                foreach (BuildingInstance bi in b.GetComponentsInChildren<BuildingInstance>(false))
                {
                    if (bi.Type == BuildingType.Flak) continue; // Flaks never block line of sight
                    foreach (Renderer r in bi.GetComponentsInChildren<Renderer>(false))
                        if ((r is MeshRenderer || r is SkinnedMeshRenderer) && r.enabled) boxes.Add(r);
                }

            boxesValid = true;
        }
    }
}
