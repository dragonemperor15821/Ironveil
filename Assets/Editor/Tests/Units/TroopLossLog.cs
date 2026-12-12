using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Ironveil.Units.Tests
{
    /// <summary>
    /// Fail-fast diagnostics for play-mode tests (2026-12-11): records every watched troop's destruction individually -
    /// identity and serial, the state IMMEDIATELY BEFORE destruction (captured on the lethal hit, which UnitHealth raises
    /// before Died - the Died handlers set the Dead state), death position, the lethal hit and its source, and the Flak
    /// picture at that moment (NPC Flak shots and damage so far, which bases' Flak bands cover the death position, the
    /// nearest other base). Observation only: nothing about destruction or deployment is changed.
    /// </summary>
    internal sealed class TroopLossLog : IDisposable
    {
        private sealed class Watched
        {
            public GroundUnit unit;
            public UnitState stateAtLastHit;
            public string lastHit = "no recorded hit";
            public Action<UnitHealth, float, GroundUnit> damaged;
            public Action<UnitHealth, GroundUnit> died;
        }

        private readonly List<Watched> watched = new List<Watched>();
        private readonly List<string> losses = new List<string>();
        private readonly Vector3? home;
        private readonly Func<UnitState, bool> counts;

        public IReadOnlyList<string> Losses => losses;
        public int Count => losses.Count;

        /// <param name="units">Troops to watch.</param>
        /// <param name="homePosition">Optional Home Base position (distance reported).</param>
        /// <param name="countsWhen">Optional filter on the state before destruction (e.g. only troops not yet Ready).</param>
        public TroopLossLog(IEnumerable<GroundUnit> units, Vector3? homePosition = null, Func<UnitState, bool> countsWhen = null)
        {
            home = homePosition;
            counts = countsWhen;
            foreach (GroundUnit u in units)
            {
                if (u == null) continue;
                var w = new Watched { unit = u, stateAtLastHit = u.State };
                w.damaged = (h, amount, by) =>
                {
                    w.stateAtLastHit = w.unit.State; // still the live state: Died (and the Dead state) comes after this
                    w.lastHit = $"{amount:0} damage from " + (by != null ? $"{by.Definition?.displayName ?? by.name} #{by.Serial} ({by.OwnerId})" : "a non-unit source (Flak shell or other)") + $" at t={Time.time:0.00}";
                };
                w.died = (h, by) => Record(w, by);
                u.Health.Damaged += w.damaged;
                u.Health.Died += w.died;
                watched.Add(w);
            }
        }

        private void Record(Watched w, GroundUnit killer)
        {
            if (counts != null && !counts(w.stateAtLastHit)) return;
            GroundUnit u = w.unit;
            Vector3 p = u.transform.position;
            var covering = new List<string>();
            BaseController nearest = null;
            float nearestD = float.MaxValue;
            foreach (BaseController b in Object.FindObjectsByType<BaseController>(FindObjectsInactive.Exclude))
            {
                if (b == null || b.OwnerId == u.OwnerId) continue;
                float d = Flat(b.transform.position - p);
                if (d < nearestD) { nearestD = d; nearest = b; }
                BaseFlakDefence def = BaseConstruction.GetDefence(b);
                if (def != null && def.CanEngage(u.AimPoint))
                    covering.Add($"{b.BaseId} (L{def.FlakLevel} band {def.RangeUnity.Minimum:0}-{def.RangeUnity.Maximum:0}, {FlakLevelRanges.Distance3D(b.transform.position, u.AimPoint):0.00} away)");
            }

            losses.Add($"{u.Definition?.displayName ?? u.name} '{u.name}' (serial {u.Serial}) destroyed while {w.stateAtLastHit} at {p:F2}" +
                       (home.HasValue ? $", {Flat(p - home.Value):0.00} from the Home Base" : "") +
                       $"; lethal hit: {w.lastHit}; killer: " + (killer != null ? $"{killer.Definition?.displayName ?? killer.name} #{killer.Serial} ({killer.OwnerId})" : "non-unit source") +
                       $"; NPC Flak so far: {FlakFireControl.Shots} shots, {FlakFireControl.DamageApplied:0} damage applied" +
                       $"; Flak bands covering the position: {(covering.Count > 0 ? string.Join(", ", covering) : "none")}" +
                       (nearest != null ? $"; nearest other base {nearest.BaseId} ({nearest.OwnerId}) {nearestD:0.00} away" : ""));
        }

        public string Report() => string.Join("\n", losses.Select((l, i) => $"  {i + 1}. {l}"));

        public void Dispose()
        {
            foreach (Watched w in watched)
            {
                if (w.unit == null || w.unit.Health == null) continue;
                w.unit.Health.Damaged -= w.damaged;
                w.unit.Health.Died -= w.died;
            }

            watched.Clear();
        }

        private static float Flat(Vector3 v) { v.y = 0f; return v.magnitude; }
    }
}
