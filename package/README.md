# AutoTorch

Never run around your base refuelling torches again.

- **Source & Releases (MIT):** [GitHub](https://github.com/DarthJML/ValheimAutoTorch)

Every torch, sconce, brazier, jack-o-turnip, campfire and hearth keeps itself fuelled from chests nearby. Put resin (or wood, or whatever that fire burns) in a chest, and AutoTorch tops the fires up for you.

## How it works
- Every 2 minutes it checks each fire. If a fire is not full, it takes exactly the missing fuel from a chest within reach (32 m by default, which is 16 floor tiles).
- It always leaves at least 1 of the fuel item in each chest, so sorting mods (like Robotic Inbox: Cybercrate Edition) keep sending that item to the same chest.
- Only one player ever feeds a given fire, so there is no double feeding in multiplayer.
- No new pieces and no new items. You can add it to or remove it from an existing world at any time.

## Custom torch flame colors & RGB modes (new in 1.1.0)
- `Visual.FlameColor` defaults to `Vanilla`, so your fires look completely normal unless you change it.
- Press **`F8`** in-game to cycle torch and brazier flame colors and RGB modes live (`Vanilla`, `Cyan`, `Gold`, `Green`, `Purple`, `Red`, `Blue`, `Orange`, `Pink`, `White`, `Rainbow`, `Aurora`, saves automatically; `[F8] Flame color` shows on torch hover). If you also install **Sort & Search**, click **`Theme`** inside the Search tab for a full visual Base Theme Studio.
- Effects (`Visual.FlameEffect`): `Solid`, `Pulse` (breathing), `Rainbow` (spatial RGB wave across torches), `Aurora` (Northern Lights wave).
- `Visual.ColorWoodFires` defaults to `false`, so campfires and hearths stay warm orange while wall torches, sconces and braziers take your custom color (toggleable in-game inside Sort & Search's Theme Studio).

## Settings (`BepInEx/config/com.darthjml.autotorch.cfg`)
| Setting | Default | What it does |
|---|---|---|
| `General.Enabled` | true | Turn the mod on or off |
| `General.Radius` | 32 | How far (in meters) from each fire it looks for chests |
| `General.CheckSeconds` | 120 | Seconds between checks |
| `General.RefuelOnlyAtNight` | false | Only top fires up at night. They still burn during the day; most fires can't be turned off. |
| `Fuel.IncludeWoodFires` | true | Also feed campfires, hearths, bonfires and hot tubs |
| `Fuel.KeepInChest` | 1 | Always leave this many of the fuel item in each chest |
| `Fuel.NeverUseTheseItems` | (empty) | Fuel items it should never take, separated by commas |
| `Visual.FlameColor` | Vanilla | Optional flame & light color (`Vanilla`, `Cyan`, `Gold`, `Green`, `Purple`, `Red`, `Blue`, `Orange`, `Pink`, `White`, or `#RRGGBB`). Client-only, applies live. |
| `Visual.CycleColorKey` | F8 | In-game hotkey to cycle torch flame colors live (set to `None` to disable). Client-only. |
| `Visual.ColorWoodFires` | false | Also tint wood-burning campfires/hearths when `FlameColor` is set |
| `Visual.ShowColorHintInHover` | true | Show the `[F8] Flame color` hint when hovering over a torch or brazier |
| `Cheat.AlwaysLitNoFuel` | false | Cheat: keeps every fire full without using any fuel |
| `General.Debug` | false | Log every refuel |

## Multiplayer
Install it on every player. The player who owns a fire (usually the nearest one) feeds it from chests they can open. It adds no pieces or network messages, so it should not need the server, but that has only been tested solo so far.

## Pairs well with
All three mods share the same optional color presets so you can theme your whole base:
- **[Robotic Inbox: Cybercrate Edition](https://thunderstore.io/c/valheim/p/DarthJML/RoboticInbox/)** ([source](https://github.com/DarthJML/ValheimRoboticInbox)): inspired by the *7 Days to Die* Robotic Inbox by **Jonathan Robertson (Kanaverum)**. The Cybercrate sorts your resin into a chest, and AutoTorch burns it from there.
- **[Sort & Search](https://thunderstore.io/c/valheim/p/DarthJML/SortAndSearch/)** ([source](https://github.com/DarthJML/ValheimSortAndSearch)): search every chest in your base, pull items straight into your bag or open crate, ping chests with glowing beams, and sort crafting recipes.
