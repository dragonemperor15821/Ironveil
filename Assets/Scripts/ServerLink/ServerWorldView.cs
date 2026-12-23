// Shows one map of the Iron Veil server in this scene: every base and every group the server says you can see.
// VIEW ONLY for now: the server decides everything, nothing is sent back yet (orders come in the next step).
//
// Put this on an empty GameObject in an empty scene, set Map Id, press Play (see README.md).
// Prefabs are optional: without them bases are drawn as flat cylinders and groups as small boxes,
// coloured by owner (yours green, allies blue, enemies red, neutral grey).
using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace IronVeil.ServerLink
{
    public class ServerWorldView : MonoBehaviour
    {
        [Serializable]
        public class TypePrefab
        {
            [Tooltip("Base type from the server: tank, air, heavy (helibase), train, harbor, home ...")]
            public string baseType;
            public GameObject prefab;
        }

        [Serializable]
        public class UnitPrefab
        {
            [Tooltip("Unit key from the server (game/unit_stats.json), for example tiger, m4_sherman, wespe")]
            public string unitKey;
            public GameObject prefab;
        }

        [Header("Server")]
        [Tooltip("Used in the Editor and in builds not hosted on the game website. "
                 + "Can be overridden on this PC in Iron Veil > Server Link login.")]
        public string serverUrl = "https://ironveil-testserver.duckdns.org";
        [Tooltip("The map's number in the server's addresses: the 12 in /play/12/")]
        public int mapId = 1;
        [Tooltip("Seconds between two updates (the browser game uses about 1)")]
        [Min(0.5f)] public float refreshSeconds = 1f;

        [Header("Scale")]
        [Tooltip("Unity units per server map unit. 0.05 = 1 coord (20 map units) is 1 Unity unit; a 170 km map is 8,500 units wide.")]
        public float unitsPerMapUnit = 0.05f;
        [Tooltip("Drop bases and groups onto colliders below them (terrain). Off = everything at height 0.")]
        public bool snapToGround = true;
        public LayerMask groundLayers = ~0;

        [Header("Looks (all optional)")]
        public GameObject defaultBasePrefab;
        public List<TypePrefab> basePrefabs = new List<TypePrefab>();
        public GameObject defaultGroupPrefab;
        public List<UnitPrefab> unitPrefabs = new List<UnitPrefab>();
        public float baseMarkerSize = 4f;
        public float groupMarkerSize = 1f;
        public Color mineColor = new Color(0.30f, 0.85f, 0.35f);
        public Color allyColor = new Color(0.30f, 0.60f, 1.00f);
        public Color enemyColor = new Color(0.95f, 0.25f, 0.20f);
        public Color neutralColor = new Color(0.65f, 0.65f, 0.65f);
        [Tooltip("Also colour your own prefabs by owner (off = only the plain markers are coloured)")]
        public bool tintPrefabs = false;

        [Header("Status (read only)")]
        [SerializeField] string status = "not started";
        [SerializeField] string mapName;
        [SerializeField] int basesShown, groupsShown, myPlayerId;

        public MapInfo Map { get; private set; }
        public MapState State { get; private set; }
        /// <summary>Raised after every update from the server (for HUDs and menus).</summary>
        public event Action<MapState> StateUpdated;

        ServerConnection server;
        float stateReceivedAt;                    // Time.time when State arrived, minus its age
        readonly Dictionary<int, BaseView> bases = new Dictionary<int, BaseView>();
        readonly Dictionary<int, GroupView> groups = new Dictionary<int, GroupView>();
        Transform basesRoot, groupsRoot;

        class BaseView { public GameObject go; public SiteInfo site; public Relation shown = (Relation)(-1); public string prefabType; }
        class GroupView { public GameObject go; public GroupState g; public string unit; public Vector3 shownPos; public bool placed; public bool fromPrefab; }

        void Start()
        {
            basesRoot = new GameObject("Server bases").transform;
            basesRoot.SetParent(transform, false);
            groupsRoot = new GameObject("Server groups").transform;
            groupsRoot.SetParent(transform, false);
            server = new ServerConnection(serverUrl);
            StartCoroutine(Run());
        }

        IEnumerator Run()
        {
            // 1. the map itself, once
            while (Map == null)
            {
                status = "loading map " + mapId + " from " + server.BaseUrl + " ...";
                object json = null;
                yield return server.GetJson($"/api/maps/{mapId}/static/", (j, code) => json = j);
                if (json == null)
                {
                    status = "map not loaded: " + server.LastError + " (trying again in 5 s)";
                    Debug.LogWarning("[ServerLink] " + status);
                    yield return new WaitForSeconds(5);
                    continue;
                }
                Map = MapInfo.From(json);
                mapName = Map.name;
                foreach (var s in Map.sites) MakeBase(s);
            }

            // 2. the live state, every refreshSeconds
            bool claim = true;                     // take over the "one game tab" from a browser tab
            while (true)
            {
                float t0 = Time.realtimeSinceStartup;
                object json = null; long code = 0;
                yield return server.GetJson($"/api/maps/{mapId}/state/?since=0&idle=0" + (claim ? "&claim=1" : ""), (j, c) => { json = j; code = c; });
                if (json != null)
                {
                    claim = false;
                    float trip = Time.realtimeSinceStartup - t0;
                    State = MapState.From(json);
                    stateReceivedAt = Time.time - State.age - trip / 2f;
                    myPlayerId = State.myId;
                    ApplyState(State);
                    status = "live";
                    StateUpdated?.Invoke(State);
                }
                else
                {
                    status = "update failed: " + server.LastError;
                    if (code == 409) claim = true;     // another tab has the game open: take it back next time
                }
                float wait = refreshSeconds - (Time.realtimeSinceStartup - t0);
                if (code == 429) wait = Mathf.Max(wait, 3f);   // "too many refreshes": slow down
                if (wait > 0) yield return new WaitForSeconds(wait);
            }
        }

        // ---------------------------------------------------------------- positions
        /// <summary>Server map position (x right, y down) to a Unity position on the ground plane (X right, Z north).</summary>
        public Vector3 ToWorld(float mapX, float mapY)
        {
            float h = Map != null ? Map.height : 0f;
            var p = new Vector3(mapX * unitsPerMapUnit, 0f, (h - mapY) * unitsPerMapUnit);
            if (snapToGround && Physics.Raycast(p + Vector3.up * 5000f, Vector3.down, out var hit, 10000f, groundLayers, QueryTriggerInteraction.Ignore))
                p.y = hit.point.y;
            return p;
        }

        /// <summary>Unity position back to server map units (for orders later).</summary>
        public Vector2 ToMap(Vector3 world)
        {
            float h = Map != null ? Map.height : 0f;
            return new Vector2(world.x / unitsPerMapUnit, h - world.z / unitsPerMapUnit);
        }

        // ---------------------------------------------------------------- bases
        void MakeBase(SiteInfo s)
        {
            var v = new BaseView { site = s };
            bases[s.id] = v;
            Rebuild(v, s.type);
        }

        void Rebuild(BaseView v, string type)
        {
            if (v.go != null) Destroy(v.go);
            var prefab = BasePrefabFor(type);
            if (prefab != null)
                v.go = Instantiate(prefab, basesRoot);
            else
            {
                v.go = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                v.go.transform.SetParent(basesRoot, false);
                v.go.transform.localScale = new Vector3(baseMarkerSize, 0.2f, baseMarkerSize);
                var col = v.go.GetComponent<Collider>();
                if (col != null) DestroyImmediate(col);   // markers must not catch the ground raycast of other objects
            }
            v.go.name = $"Base {v.site.id} {v.site.name} ({type})";
            v.go.transform.position = ToWorld(v.site.x, v.site.y);
            v.prefabType = type;
            v.shown = (Relation)(-1);
            var info = v.go.GetComponent<ServerBaseInfo>();
            if (info == null) info = v.go.AddComponent<ServerBaseInfo>();
            info.siteId = v.site.id;
            info.siteName = v.site.name;
        }

        GameObject BasePrefabFor(string type)
        {
            foreach (var p in basePrefabs) if (p.prefab != null && p.baseType == type) return p.prefab;
            return defaultBasePrefab;
        }

        // ---------------------------------------------------------------- state
        void ApplyState(MapState s)
        {
            basesShown = 0;
            foreach (var b in s.bases)
            {
                if (!bases.TryGetValue(b.id, out var v)) continue;
                basesShown++;
                if (!string.IsNullOrEmpty(b.type) && b.type != v.prefabType) Rebuild(v, b.type);
                var rel = s.RelationTo(b.owner);
                if (rel != v.shown) { if (tintPrefabs || BasePrefabFor(v.prefabType) == null) Tint(v.go, ColorFor(rel)); v.shown = rel; }
                var info = v.go.GetComponent<ServerBaseInfo>();
                info.Set(b, rel, s.players.TryGetValue(b.owner, out var p) ? p.name : (b.owner == 0 ? "Neutral" : "?"));
            }

            var seen = new HashSet<int>();
            foreach (var g in s.groups)
            {
                seen.Add(g.id);
                if (!groups.TryGetValue(g.id, out var v)) { v = new GroupView(); groups[g.id] = v; }
                v.g = g;
                string unit = g.MainUnit;
                if (v.go == null || v.unit != unit)
                {
                    if (v.go != null) Destroy(v.go);
                    v.go = MakeGroupObject(unit, out v.fromPrefab);
                    v.unit = unit;
                    v.placed = false;
                }
                v.go.name = $"Group {g.id} {unit} x{g.Vehicles} (owner {g.owner})";
                if (tintPrefabs || !v.fromPrefab) Tint(v.go, ColorFor(s.RelationTo(g.owner)));
            }
            var gone = new List<int>();
            foreach (var kv in groups) if (!seen.Contains(kv.Key)) gone.Add(kv.Key);
            foreach (var id in gone) { if (groups[id].go != null) Destroy(groups[id].go); groups.Remove(id); }
            groupsShown = groups.Count;
        }

        GameObject MakeGroupObject(string unit, out bool fromPrefab)
        {
            GameObject prefab = defaultGroupPrefab;
            foreach (var p in unitPrefabs) if (p.prefab != null && p.unitKey == unit) { prefab = p.prefab; break; }
            fromPrefab = prefab != null;
            GameObject go;
            if (prefab != null) go = Instantiate(prefab, groupsRoot);
            else
            {
                go = GameObject.CreatePrimitive(PrimitiveType.Cube);
                go.transform.SetParent(groupsRoot, false);
                go.transform.localScale = Vector3.one * groupMarkerSize;
                var col = go.GetComponent<Collider>();
                if (col != null) DestroyImmediate(col);
            }
            return go;
        }

        // ---------------------------------------------------------------- smooth movement between updates
        void Update()
        {
            if (Map == null || State == null) return;
            // the server's positions are from its last game tick; move every group on along its route since then
            float since = Mathf.Max(0f, Time.time - stateReceivedAt);
            foreach (var v in groups.Values)
            {
                if (v.go == null || v.g == null) continue;
                Vector2 m = Advance(v.g, v.g.speed * Map.gameSpeed * since);
                Vector3 target = ToWorld(m.x, m.y);
                if (!v.placed || (target - v.shownPos).sqrMagnitude > 2500f) { v.shownPos = target; v.placed = true; }
                else v.shownPos = Vector3.Lerp(v.shownPos, target, 1f - Mathf.Exp(-6f * Time.deltaTime));
                Vector3 dir = target - v.go.transform.position; dir.y = 0;
                v.go.transform.position = v.shownPos;
                if (dir.sqrMagnitude > 1e-4f) v.go.transform.rotation = Quaternion.Slerp(v.go.transform.rotation, Quaternion.LookRotation(dir), 1f - Mathf.Exp(-5f * Time.deltaTime));
            }
        }

        /// <summary>Where a group is after driving `distance` map units along its route from its last known spot.</summary>
        static Vector2 Advance(GroupState g, float distance)
        {
            var p = new Vector2(g.x, g.y);
            if (distance <= 0 || g.path.Count == 0) return p;
            foreach (var w in g.path)
            {
                float d = Vector2.Distance(p, w);
                if (d >= distance) return p + (w - p) * (distance / Mathf.Max(d, 1e-4f));
                distance -= d;
                p = w;
            }
            return p;                              // arrived at the end of its route
        }

        // ---------------------------------------------------------------- colours
        Color ColorFor(Relation r) => r == Relation.Mine ? mineColor : r == Relation.Ally ? allyColor
                                    : r == Relation.Enemy || r == Relation.Unknown ? enemyColor : neutralColor;

        static MaterialPropertyBlock block;
        static void Tint(GameObject go, Color c)
        {
            block ??= new MaterialPropertyBlock();
            foreach (var r in go.GetComponentsInChildren<Renderer>())
            {
                r.GetPropertyBlock(block);
                block.SetColor("_BaseColor", c);   // URP Lit
                block.SetColor("_Color", c);       // built-in / unlit
                r.SetPropertyBlock(block);
            }
        }
    }
}
