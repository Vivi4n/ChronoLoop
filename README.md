# Chrono Fire! Loop

Plugin for Chrono ShadowHunter and Chrono ShadowSlayer (same skills) in Skua, VibeSkua and VibeSkuffle. One DLL is built for all three.

- **Ultra / Atk / Def / Dodge skill sets:** plays the rotation itself, with Fire! during the global cooldown and Gunslinger Stance.
  It plays these when the saved set is exactly the one listed below.
- **Your own rotation:** plays your list in your order, with the same timing. See [Make your own rotation](#make-your-own-rotation).
- **Sets with rules or Use if Available:** the client runs them the normal way, and Fire! repeats like an auto-attack.

| Set | Keys |
|---|---|
| Ultra | `34444-2-[4 and 1 spam]-2-441144-5-2` |
| Atk | `44442-[4 and 1 spam]-(52, or 2 if 5 isn't ready)-4411445-2` |
| Def | `34444-2-[4 and 1 spam]-5-2` |
| Dodge | `441144-2-4-[4 and 1 spam]-5-wait-5-2` |

Please treat these skillsets as examples from purely testing in classhall. You'd most definitely be better off creating your own rotations. Explanations for all of these follow below --

In the spam, 4 goes out whenever it is ready and 1 fills the gaps, until the mana runs out. The last round is kept for a 4.

Dodge fires nothing between the 2 and the first 4, so Gunslinger Stance opens with that 4. The second 5 goes out without a Reload, as soon as it is off cooldown. If the game refuses it, or the target dies first, the plugin moves on to the 2.

The 2 that starts Gunslinger Stance and the 5 after `441144` in Atk and Ultra try to build up 4 Temporal Rifts first. If a 4 went missing, the plugin adds one (after a 2 if the cylinder is empty) and logs it. Top-ups are best-effort: if Rift stacks cannot be read or stop increasing, the plugin still executes the requested 2 or 5 rather than dropping that rotation step. When Chaos Rift is active, it skips the top-up so the next 5 can clear it. With **Reset on Target Change** enabled, switching to another target resets the rotation to its first step. With it disabled, the current step is retained across targets.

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
Save these for Chrono ShadowHunter or Chrono ShadowSlayer, under the mode with the same name and with **Wait for Cooldown**. The numbers are Skua's skill numbers, one lower than the keys in game. If you change the order, the plugin plays it as your own rotation instead. Do bear in mind that these are just examples and you might find better success creating your own.

```
Ultra: 2|3|3|3|3|1|3|0|0|3|0|0|3|0|0|1|3|3|0|0|3|3|4|1
Atk:   3|3|3|3|1|3|0|0|0|3|0|0|0|3|0|0|0|4|1|3|3|0|0|3|3|4|1
Def:   2|3|3|3|3|1|3|0|0|3|0|0|3|0|0|4|1
Dodge: 3|3|0|0|3|3|1|3|0|0|3|0|0|3|0|0|3|4|4|1
```

## Make your own rotation
Save any order of these skills with **Wait for Cooldown** and no rules on them:

| Number | Key | Skill |
|---|---|---|
| `0` | 1 | Fire! |
| `1` | 2 | Reload |
| `2` | 3 | Tracer Rounds |
| `3` | 4 | FMJ Rounds |
| `4` | 5 | Silver Bullet |

For example, `3|3|3|3|1|3|0|0|4|1` is `4444-2-[4 and 1 spam]-5-2`.

- **1s** go out during the global cooldown, as fast as your haste and ping allow. If there are 4s or 3s after them in the same cylinder, those get their rounds first.
- **Gunslinger Stance:** the 4s and 1s after the 2 become free spam until the mana runs out, then the list goes on. If you only list 1s there, it only spams 1s.
- **A 2 after four or more 3s and 4s** waits for 4 Temporal Rifts, and adds a 4 if one went missing.
- **Empty cylinder:** 4s, 3s and 1s are skipped until the next 2 or 5 in the list. If you have a 4 or 3 after a 5, or no 2 at all, the plugin reloads for you.
- **`4|4`** is a double nuke: the second 5 goes out without a Reload.

The log shows `Playing your own rotation (...)` when it takes over.

## Build
    dotnet build -c Release -p:SkuaAssemblies="C:\Program Files\Skua\Assemblies"

Build against original Skua 1.4.x: that DLL also loads in the 2.x clients, but not the other way around.
