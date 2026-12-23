// What the Iron Veil server sends, as plain C# classes. Built from the parsed JSON (MiniJson).
//   GET /api/maps/<id>/static/  -> MapInfo   (once: map size, base sites, unit list)
//   GET /api/maps/<id>/state/   -> MapState  (every second: bases, groups, players, your resources)
// Positions are map units: x to the right, y DOWN (as on the 2D map). 1 coord = 20 map units, 100 map units = 1 km.
using System.Collections.Generic;

namespace IronVeil.ServerLink
{
    public class SiteInfo
    {
        public int id;
        public string name;
        public float x, y;          // map units
        public string type;         // base type: "tank", "air", "heavy" (helibase), "train", "harbor", "home", ...
    }

    public class MapInfo
    {
        public int id;
        public string name;
        public string era;          // "ww2" or "modern"
        public float width, height; // map units
        public float gameSpeed = 1; // game seconds per real second (1 on the real server)
        public float unitsPerKm = 100;
        public float coord = 20;    // map units per coord
        public readonly List<SiteInfo> sites = new List<SiteInfo>();
        public readonly Dictionary<string, string> unitLabels = new Dictionary<string, string>();

        public static MapInfo From(object json)
        {
            var d = MiniJson.Obj(json);
            var m = new MapInfo
            {
                id = MiniJson.Int(MiniJson.Get(d, "id")),
                name = MiniJson.Str(MiniJson.Get(d, "name")),
                era = MiniJson.Str(MiniJson.Get(d, "era"), "ww2"),
                width = (float)MiniJson.Num(MiniJson.Get(d, "width")),
                height = (float)MiniJson.Num(MiniJson.Get(d, "height")),
                gameSpeed = (float)MiniJson.Num(MiniJson.Get(d, "game_speed"), 1),
                unitsPerKm = (float)MiniJson.Num(MiniJson.Get(d, "units_per_km"), 100),
                coord = (float)MiniJson.Num(MiniJson.Get(d, "coord"), 20),
            };
            foreach (var o in MiniJson.Arr(MiniJson.Get(d, "sites")) ?? new List<object>())
            {
                var a = MiniJson.Arr(o);           // [id, name, x, y, type]
                if (a == null) continue;
                m.sites.Add(new SiteInfo
                {
                    id = MiniJson.Int(MiniJson.At(a, 0)),
                    name = MiniJson.Str(MiniJson.At(a, 1)),
                    x = (float)MiniJson.Num(MiniJson.At(a, 2)),
                    y = (float)MiniJson.Num(MiniJson.At(a, 3)),
                    type = MiniJson.Str(MiniJson.At(a, 4)),
                });
            }
            var units = MiniJson.Obj(MiniJson.Get(d, "units"));
            if (units != null)
                foreach (var kv in units)
                    m.unitLabels[kv.Key] = MiniJson.Str(MiniJson.Get(MiniJson.Obj(kv.Value), "label"), kv.Key);
            return m;
        }
    }

    public class BaseState
    {
        public int id;
        public char status;         // 'a' = active, 'd' = disabled (turrets down, can be captured), 'a' also for an enemy base out of sight
        public int owner;           // player id; 0 = neutral; -1 = an enemy base out of sight (owner unknown)
        public int? turrets;        // number of flaks (null = out of sight)
        public int? defenseLevel;   // Base Defense level 1..4 (null = out of sight)
        public int command;         // Base Command level (at least 1)
        public float? captureProgress; // 0..100 while someone is capturing it
        public int? capturePlayer;
        public string type;
        public bool newcomer;       // yellow newcomer base
        public bool visible;        // inside your sight
        public bool hostileNeutral; // a red neutral base (shoots at everyone)

        public static BaseState From(object json)
        {
            // [id, status letter, owner, turrets, defense, command, capture %, capturer, paused, type, newcomer, aim, visible,
            //  layout, ...next turret..., making, turret health, hostile neutral, -, special]  (see game/engine/view.py)
            var a = MiniJson.Arr(json);
            if (a == null) return null;
            var t = MiniJson.At(a, 3);
            var def = MiniJson.At(a, 4);
            var cap = MiniJson.At(a, 6);
            var capP = MiniJson.At(a, 7);
            string st = MiniJson.Str(MiniJson.At(a, 1), "a");
            return new BaseState
            {
                id = MiniJson.Int(MiniJson.At(a, 0)),
                status = st.Length > 0 ? st[0] : 'a',
                owner = MiniJson.Int(MiniJson.At(a, 2)),
                turrets = t == null ? (int?)null : MiniJson.Int(t),
                defenseLevel = def == null ? (int?)null : MiniJson.Int(def),
                command = MiniJson.Int(MiniJson.At(a, 5), 1),
                captureProgress = cap == null ? (float?)null : (float)MiniJson.Num(cap),
                capturePlayer = capP == null ? (int?)null : MiniJson.Int(capP),
                type = MiniJson.Str(MiniJson.At(a, 9)),
                newcomer = MiniJson.Bool(MiniJson.At(a, 10)),
                visible = MiniJson.Bool(MiniJson.At(a, 12)),
            };
        }
    }

    public class GroupState
    {
        public int id;
        public int owner;
        public float x, y;                         // map units, at the server's last game tick
        public readonly List<UnityEngine.Vector2> path = new List<UnityEngine.Vector2>();   // waypoints ahead (map units)
        public string status;                      // "idle", "moving", "fighting", ...
        public float speed;                        // map units per GAME second (x MapInfo.gameSpeed = per real second)
        public readonly Dictionary<string, int> counts = new Dictionary<string, int>();   // unit key -> how many
        public float hp;                           // 0..1 of the whole group
        public string domain;                      // "ground", "air", "water", "rail"
        public bool canCapture;

        public string MainUnit
        {
            get
            {
                string best = null; int n = -1;
                foreach (var kv in counts) if (kv.Value > n) { best = kv.Key; n = kv.Value; }
                return best;
            }
        }

        public int Vehicles
        {
            get { int n = 0; foreach (var kv in counts) n += kv.Value; return n; }
        }

        public static GroupState From(object json)
        {
            var d = MiniJson.Obj(json);
            if (d == null) return null;
            var g = new GroupState
            {
                id = MiniJson.Int(MiniJson.Get(d, "id")),
                owner = MiniJson.Int(MiniJson.Get(d, "owner")),
                x = (float)MiniJson.Num(MiniJson.Get(d, "x")),
                y = (float)MiniJson.Num(MiniJson.Get(d, "y")),
                status = MiniJson.Str(MiniJson.Get(d, "status")),
                speed = (float)MiniJson.Num(MiniJson.Get(d, "speed")),
                hp = (float)MiniJson.Num(MiniJson.Get(d, "hp"), 1),
                domain = MiniJson.Str(MiniJson.Get(d, "domain"), "ground"),
                canCapture = MiniJson.Bool(MiniJson.Get(d, "capture")),
            };
            foreach (var p in MiniJson.Arr(MiniJson.Get(d, "path")) ?? new List<object>())
            {
                var xy = MiniJson.Arr(p);
                if (xy != null && xy.Count >= 2)
                    g.path.Add(new UnityEngine.Vector2((float)MiniJson.Num(xy[0]), (float)MiniJson.Num(xy[1])));
            }
            var c = MiniJson.Obj(MiniJson.Get(d, "counts"));
            if (c != null) foreach (var kv in c) g.counts[kv.Key] = MiniJson.Int(kv.Value);
            return g;
        }
    }

    public class PlayerInfo
    {
        public int id;
        public string name;
        public bool bot;
        public int alliance;        // 0 = none
        public string allianceName;
    }

    public class MapState
    {
        public float time;          // game time (seconds)
        public float age;           // real seconds between the server's last game tick and its answer
        public readonly List<BaseState> bases = new List<BaseState>();
        public readonly List<GroupState> groups = new List<GroupState>();
        public readonly Dictionary<int, PlayerInfo> players = new Dictionary<int, PlayerInfo>();
        public int myId;            // 0 = you have no base on this map yet
        public int gold;
        public readonly Dictionary<string, long> resources = new Dictionary<string, long>();
        public readonly Dictionary<string, long> storage = new Dictionary<string, long>();

        public static MapState From(object json)
        {
            var d = MiniJson.Obj(json);
            var s = new MapState
            {
                time = (float)MiniJson.Num(MiniJson.Get(d, "time")),
                age = (float)MiniJson.Num(MiniJson.Get(d, "age")),
            };
            foreach (var o in MiniJson.Arr(MiniJson.Get(d, "bases")) ?? new List<object>())
            {
                var b = BaseState.From(o);
                if (b != null) s.bases.Add(b);
            }
            foreach (var o in MiniJson.Arr(MiniJson.Get(d, "groups")) ?? new List<object>())
            {
                var g = GroupState.From(o);
                if (g != null) s.groups.Add(g);
            }
            var players = MiniJson.Obj(MiniJson.Get(d, "players"));
            if (players != null)
                foreach (var kv in players)
                {
                    var p = MiniJson.Obj(kv.Value);
                    if (!int.TryParse(kv.Key, out int pid)) continue;
                    s.players[pid] = new PlayerInfo
                    {
                        id = pid,
                        name = MiniJson.Str(MiniJson.Get(p, "name")),
                        bot = MiniJson.Bool(MiniJson.Get(p, "bot")),
                        alliance = MiniJson.Int(MiniJson.Get(p, "alliance")),
                        allianceName = MiniJson.Str(MiniJson.Get(p, "an")),
                    };
                }
            var me = MiniJson.Obj(MiniJson.Get(d, "me"));
            if (me != null)
            {
                s.myId = MiniJson.Int(MiniJson.Get(me, "id"));
                s.gold = MiniJson.Int(MiniJson.Get(me, "gold"));
                var r = MiniJson.Obj(MiniJson.Get(me, "resources"));
                if (r != null) foreach (var kv in r) s.resources[kv.Key] = (long)MiniJson.Num(kv.Value);
                var st = MiniJson.Obj(MiniJson.Get(me, "storage"));
                if (st != null) foreach (var kv in st) s.storage[kv.Key] = (long)MiniJson.Num(kv.Value);
            }
            return s;
        }

        /// <summary>How a base or group owner relates to you.</summary>
        public Relation RelationTo(int owner)
        {
            if (owner == 0) return Relation.Neutral;
            if (owner < 0) return Relation.Unknown;
            if (myId != 0 && owner == myId) return Relation.Mine;
            if (myId != 0 && players.TryGetValue(myId, out var me) && me.alliance != 0
                && players.TryGetValue(owner, out var other) && other.alliance == me.alliance)
                return Relation.Ally;
            return Relation.Enemy;
        }
    }

    public enum Relation { Mine, Ally, Enemy, Neutral, Unknown }
}
