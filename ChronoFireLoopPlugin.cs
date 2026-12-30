using System.Diagnostics;
using Skua.Core.Interfaces;
using Skua.Core.Models.Skills;

namespace Skua.Plugin.ChronoFireLoop;

/// <summary>
/// Chrono ShadowHunter's and Chrono ShadowSlayer's Fire! (key 1 / skill 0) sits in the auto-attack slot but is typed "p", so the game never
/// repeats it. While skills are running (Auto tab or a bot) this plugin either
/// - plays the rotation itself, if the loaded skill set is a fixed order: the built-in Ultra, Atk, Def or Dodge, or the user's own (see <see cref="Rotation"/>), or
/// - for any other set of these classes, types Fire! "aa" so the game repeats it like an auto-attack.
/// </summary>
public class ChronoFireLoopPlugin : ISkuaPlugin
{
    internal const string LogTag = "[Chrono Fire! Loop]";
    // The same class under two names, with the same skills.
    private static readonly string[] ClassNames = ["Chrono ShadowHunter", "Chrono ShadowSlayer"];
    private const string Slot = "world.actions.active.0";
    private const int TickMs = 100;
    private const int SlowTicks = 5;

    public string Name => "Chrono Fire! Loop";
    public string Author => "Vivi4n";
    public string Description => "Chrono ShadowHunter and Chrono ShadowSlayer: repeats Fire! like an auto-attack and plays the Ultra, Atk, Def and Dodge rotations, or your own, with Fire! during the global cooldown.";
    public string OptionsStorage => "ChronoFireLoop";
    public List<IOption> Options { get; } = new();

    private readonly HashSet<string> _reported = new();
    private CancellationTokenSource? _cts;
    private IScriptInterface _bot = null!;
    private bool _looping;
    private bool _announced;
    private RotationProvider? _rotation;
    private (ISkillProvider Provider, int Skills)? _loading;
    private long _pressedAt;

    public void Load(IServiceProvider provider, IPluginHelper helper)
    {
        _bot = provider.GetService(typeof(IScriptInterface)) as IScriptInterface
               ?? throw new InvalidOperationException("This client does not provide IScriptInterface to plugins.");
        _cts = new CancellationTokenSource();
        CancellationToken token = _cts.Token;
        _ = Task.Run(() => Watch(token));
    }

    public void Unload() => _cts?.Cancel();

    private async Task Watch(CancellationToken token)
    {
        bool isClass = false, wasRunning = false;
        for (int tick = 0; !token.IsCancellationRequested; tick++)
        {
            try
            {
                bool running = _bot.Skills.TimerRunning;
                bool slow = tick % SlowTicks == 0;
                if (slow || running != wasRunning) // take over right away when skills start
                    isClass = running && _bot.Player.LoggedIn
                              && ClassNames.Contains(_bot.Player.CurrentClass?.Name, StringComparer.OrdinalIgnoreCase);

                wasRunning = running;

                bool rotation = UpdateRotation(running && isClass);
                UpdateLoop(running && isClass && !rotation, slow);
            }
            catch (Exception e)
            {
                // Game data is missing for a moment during logins and map changes; try again next tick.
                Report(e);
            }

            try { await Task.Delay(TickMs, token); } catch (OperationCanceledException) { }
        }

        try
        {
            UpdateRotation(false);
            UpdateLoop(false, true);
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

    /// <summary>Swaps the rotation in for a matching skill set, and out again for other classes.</summary>
    /// <returns>Whether the rotation is in charge.</returns>
    private bool UpdateRotation(bool wanted)
    {
        ISkillProvider? current = _bot.Skills.OverrideProvider;
        if (_rotation is not null && !ReferenceEquals(current, _rotation))
        {
            _rotation.ReleaseFireKey(detach: true);
            _rotation = null;
        }
        if (current is RotationProvider own)
        {
            // Left in place when skills merely stop, so starting them again works.
            if (!wanted && (_cts!.IsCancellationRequested || _bot.Skills.TimerRunning))
            {
                _bot.Skills.SetProvider(own.Inner);
                own.ReleaseFireKey(detach: true);
                _rotation = null;
            }
            else if (!wanted || own.IsPaused)
            {
                own.ReleaseFireKey(detach: false);
            }
            return wanted;
        }

        if (!wanted || current is null || RotationProvider.Match(current, _bot.Skills.SkillUseMode == SkillUseMode.WaitForCooldown) is not { } rotation)
        {
            _loading = null;
            return false;
        }
        // The client may still be filling the list, so wait until it is the same twice in a row.
        if (rotation.Custom && _loading != (current, rotation.SavedSet.Length))
        {
            _loading = (current, rotation.SavedSet.Length);
            return true;
        }
        _loading = null;

        _rotation = new RotationProvider(_bot, current, rotation);
        _bot.Skills.SetProvider(_rotation);
        _bot.Log($"{LogTag} Playing {(rotation.Custom ? $"your own rotation ({string.Join('|', rotation.SavedSet)})" : $"the {rotation.Name} rotation")}.");
        return true;
    }

    private void UpdateLoop(bool wanted, bool slow)
    {
        if (wanted && !RotationProvider.HoldFire(_bot))
        {
            // Checked again and again: class swaps and relogs reload the skills with typ "p".
            if (_looping)
                KeepLoopGoing();
            if ((_looping && !slow) || _bot.Flash.GetGameObject<string>($"{Slot}.nam") != "Fire!")
                return;
            if (_bot.Flash.GetGameObject<string>($"{Slot}.typ") != "aa")
                _bot.Flash.SetGameObject($"{Slot}.typ", "aa");
            _looping = true;
            if (!_announced)
                _bot.Log($"{LogTag} Fire! is now looping as an auto-attack.");
            _announced = true;
            return;
        }

        if (_looping)
        {
            if (_bot.Player.LoggedIn && _bot.Flash.GetGameObject<string>($"{Slot}.nam") == "Fire!")
                _bot.Flash.SetGameObject($"{Slot}.typ", "p");
            _looping = false;
        }
        if (!wanted && _announced)
        {
            _announced = false;
            _bot.Log($"{LogTag} Fire! is back to normal.");
        }
    }

    /// <summary>
    /// The game's loop is a one-shot timer that starts again when the server answers a shot. If a press is refused, such as
    /// on an empty cylinder or as the target dies, nothing starts it again, so press 1 like a player would.
    /// </summary>
    private void KeepLoopGoing()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (now - _pressedAt < 400 || !_bot.Player.Alive || !_bot.Player.HasTarget
            || _bot.Flash.GetGameObject<bool>("world.autoActionTimer.running")
            || now - _bot.Flash.GetGameObject<double>($"{Slot}.ts") < 700
            || _bot.Player.Mana < 15 * _bot.Flash.GetGameObject<double>("world.myAvatar.dataLeaf.sta.$cmc", 1))
            return;
        _pressedAt = now;
        _bot.Combat.ApproachTarget();
    }

    /// <summary>Logs each different error once.</summary>
    private void Report(Exception e)
    {
        Trace.WriteLine($"{LogTag} {e}");
        if (!_reported.Add($"{e.GetType().Name}: {e.Message}"))
            return;
        try { _bot.Log($"{LogTag} {e.GetType().Name}: {e.Message}"); } catch { /* nowhere left to report to */ }
    }
}
