# Server Link (Iron Veil)

These scripts connect this Unity project to the Iron Veil game server. **The server decides everything**
(resources, combat, capturing, other players); Unity shows it and, later, sends the player's orders.

Everything is in this folder and changes no other script, so it can't clash with work elsewhere in the project.

## Step 1 (now): view a live map

1. Make a new, empty scene (File > New Scene > Basic). Keep a camera and a light.
2. Add an empty GameObject, call it `Server Link`, and add the **ServerWorldView** component.
3. Set **Map Id** to the number in the game's address: `/play/12/` is map 12. You must have a base on that map
   (or it must be the training map), otherwise the server answers "not found".
4. Log in: menu **Iron Veil > Server Link login**, follow the steps in that window and press Save.
5. Press Play. The status line on the component says `live` when it works. Bases appear as flat cylinders and
   groups as boxes: green yours, blue allies, red enemies, grey neutral. They move as on the website.

Tips:
- **Unity units per map unit** sets the size: 0.05 makes 1 coord = 1 Unity unit. Move the camera far out
  (a whole map is thousands of units wide).
- Put a base prefab on **Default Base Prefab** or per base type in **Base Prefabs**, and unit prefabs per unit
  key (`tiger`, `m4_sherman`, `wespe` ... the keys of `game/unit_stats.json` on the server) in **Unit Prefabs**.
- Every base has a **ServerBaseInfo** component showing its owner, flaks, Base Defense level and capture progress.
- Other scripts can listen to `ServerWorldView.StateUpdated` to show resources, gold and so on
  (`State.resources`, `State.gold`).

## What the server sends

See the "Server guide for Unity" doc. In short:

| Address | When | What |
| --- | --- | --- |
| `GET /api/maps/<id>/static/` | once | map size, every base site `[id, name, x, y, type]`, the unit list |
| `GET /api/maps/<id>/state/` | every second | bases, groups you can see, players, your resources (`me`) |
| `POST /api/maps/<id>/action/` | on an order | next step (orders) |

Positions are server map units: x to the right, y **down**. 1 coord = 20 map units, 100 map units = 1 km.
`ServerWorldView.ToWorld()` and `ToMap()` convert between map units and Unity positions.

## Rules for this folder

- Never put a password, session cookie or other secret in a file, scene or prefab. The login window keeps the
  session on your own PC only.
- In a WebGL build hosted on the game's website, the player is already logged in: no login needed.
