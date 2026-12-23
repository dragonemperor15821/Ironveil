// Sits on every base the server link places: shows the server's data for that base in the Inspector,
// and lets other scripts (menus, labels) read it.
using UnityEngine;

namespace IronVeil.ServerLink
{
    public class ServerBaseInfo : MonoBehaviour
    {
        public int siteId;
        public string siteName;
        public string ownerName;
        public Relation relation;
        public string status;
        public int flaks = -1;              // -1 = out of sight
        public int defenseLevel = -1;
        public int commandLevel;
        public float captureProgress;       // 0..100 while being captured
        public bool newcomer;
        public bool visible;

        public BaseState Last { get; private set; }

        public void Set(BaseState b, Relation rel, string owner)
        {
            Last = b;
            relation = rel;
            ownerName = owner;
            status = b.status == 'd' ? "disabled (can be captured)" : "active";
            flaks = b.turrets ?? -1;
            defenseLevel = b.defenseLevel ?? -1;
            commandLevel = b.command;
            captureProgress = b.captureProgress ?? 0f;
            newcomer = b.newcomer;
            visible = b.visible;
        }
    }
}
