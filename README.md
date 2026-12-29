# Chrono Fire! Loop

Plugin for Chrono ShadowHunter and Chrono ShadowSlayer (same skills) in Skua, VibeSkua and VibeSkuffle. One DLL is built for all three.

- **Ultra / Atk / Def / Dodge skill sets:** plays the rotation itself, with Fire! during the global cooldown and Gunslinger Stance.
  It only takes over when the saved set is exactly the one in `Rotation.cs`; an edited set runs the normal way.
- **Any other set of these classes:** Fire! repeats like an auto-attack while skills are running.

| Set | Keys |
|---|---|
| Ultra | `34444-2-[4 and 1 spam]-2-441144-5-2` |
| Atk | `44442-[4 and 1 spam]-(52, or 2 if 5 isn't ready)-4411445-2` |
| Def | `34444-2-[4 and 1 spam]-5-2` |
| Dodge | `441144-2-4-[4 and 1 spam]-5-wait-5-2` |

Please treat these skillsets as examples from purely testing in classhall. You'd most definitely be better off creating your own rotations. Explanations for all of these follow below --

In the spam, 4 goes out whenever it is ready and 1 fills the gaps, until the mana runs out. The last round is kept for a 4.

Dodge fires nothing between the 2 and the first 4, so Gunslinger Stance opens with that 4. The second 5 goes out without a Reload, as soon as it is off cooldown. If the game refuses it, or the target dies first, the plugin moves on to the 2.

The 2 that starts Gunslinger Stance waits for 4 Temporal Rifts and fires any rounds that are left first. The 5 after `441144` in Atk and Ultra also waits for 4. If a 4 went missing, the plugin adds one (after a 2 if the cylinder is empty) and logs it.

Skua presses 1 whenever it picks a target, so a fight can start with rounds already gone. If the opening 4s won't fit, the plugin presses 2 first.

While a rotation runs, the plugin blocks every Fire! it didn't press itself, because Skua's attack call presses 1 each time a script uses it. That includes pressing 1 by hand. The key works again when skills are stopped or paused.

## Install
Close the client and copy `Skua.Plugin.ChronoFireLoop.dll` to its plugin folder:

| Client | Folder |
|---|---|
| VibeSkuffle | `%APPDATA%\VibeSkuffle\plugins` |
| VibeSkua | `%APPDATA%\VibeSkua\plugins` |
| Skua | `%APPDATA%\Skua\plugins` |

## Skill sets
Save these for Chrono ShadowHunter or Chrono ShadowSlayer, under the mode with the same name and with **Wait for Cooldown**. The numbers are Skua's skill numbers, one lower than the keys in game. The order has to match exactly, or the plugin won't play the rotation. Do bear in mind that these are just examples and you might find better success creating your own.

```
Ultra: 2|3|3|3|3|1|3|0|0|3|0|0|3|0|0|1|3|3|0|0|3|3|4|1
Atk:   3|3|3|3|1|3|0|0|0|3|0|0|0|3|0|0|0|4|1|3|3|0|0|3|3|4|1
Def:   2|3|3|3|3|1|3|0|0|3|0|0|3|0|0|4|1
Dodge: 3|3|0|0|3|3|1|3|0|0|3|0|0|3|0|0|3|4|4|1
```

## Build
    dotnet build -c Release -p:SkuaAssemblies="C:\Program Files\Skua\Assemblies"

Build against original Skua 1.4.x: that DLL also loads in the 2.x clients, but not the other way around.
