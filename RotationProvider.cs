using System.Collections;
using System.Reflection;
using System.Runtime.InteropServices;
using Skua.Core.Interfaces;
using Skua.Core.Models.Monsters;

namespace Skua.Plugin.ChronoFireLoop;

/// <summary>
/// Stands in for the skill set the client loaded and plays <paramref name="rotation"/> instead. It runs on the
/// client's own skill thread, so starting, stopping and pausing work as usual.
/// </summary>
internal sealed class RotationProvider : ISkillProvider, IGame
{
    private static readonly string[] EmptyAuras = ["Rounds Empty", "Rounds Empty!"];
    private static readonly string[] StanceAuras = ["Gunslinger Stance", "Gunslinger Stance!"];

    private readonly IScriptInterface _bot;
    private readonly RotationRunner _runner;
    private readonly PropertyInfo? _isPaused; // not part of IScriptSkill in every client
    private volatile bool _stop;
    private volatile bool _reset;
    private (int MapId, int Id, string Cell, string Name)? _runTarget;

    private const string FireMana = "world.actions.active.0.mp";
    private const int BlockedMana = 100000;
    private readonly object _keyLock = new();
    private int _normalMana;
    private bool _keyHeld;
    private bool _detached;

    public RotationProvider(IScriptInterface bot, ISkillProvider inner, Rotation rotation)
    {
        _bot = bot;
        _isPaused = bot.Skills.GetType().GetProperty("IsPaused");
        Inner = inner;
        _runner = new RotationRunner(this, rotation);
    }

    public ISkillProvider Inner { get; }

    /// <summary>
    /// The game refuses a skill it thinks you can't pay for. It is only this client's copy of the cost, which the game
    /// loads again with the class.
    /// </summary>
    void IGame.HoldFireKey(bool hold)
    {
        lock (_keyLock)
        {
            if (_detached || hold == false && !_keyHeld)
                return;
            int mana = _bot.Flash.GetGameObject<int>(FireMana);
            if (!hold)
            {
                if (mana == BlockedMana)
                    _bot.Flash.SetGameObject(FireMana, _normalMana);
                _keyHeld = false;
                return;
            }
            if (mana == BlockedMana || mana <= 0 || _bot.Flash.GetGameObject<string>("world.actions.active.0.nam") != "Fire!")
                return;
            _normalMana = mana;
            _keyHeld = true;
            _bot.Flash.SetGameObject(FireMana, BlockedMana);
        }
    }

    /// <summary>Gives key 1 back while the rotation isn't running, or for good once it is replaced.</summary>
    public void ReleaseFireKey(bool detach)
    {
        lock (_keyLock)
        {
            ((IGame)this).HoldFireKey(false);
            _detached |= detach;
        }
    }

    public bool IsPaused => _isPaused?.GetValue(_bot.Skills) is true;

    /// <summary>
    /// The built-in rotation that matches the loaded set, or else the set's own order. Sets that aren't a fixed order are left to
    /// the client: "Use if Available", rules on a skill, or skills other than 0 to 4.
    /// </summary>
    public static Rotation? Match(ISkillProvider provider, bool waitForCooldown)
    {
        // Only take over fixed-order rotations. Preserve the client's own Use if Available and rule behavior.
        if (!waitForCooldown)
            return null;

        // The clients keep the loaded set private: AdvancedSkillProvider._currentCommand.Skills (step -> skill).
        object? command = provider.GetType().GetField("_currentCommand", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(provider);
        if (command is null || HasRules(command)
            || command.GetType().GetProperty("Skills")?.GetValue(command) is not IDictionary skills)
            return null;

        int[] loaded = Enumerable.Range(0, skills.Count).Select(i => skills[i] is int skill ? skill : -1).ToArray();
        if (Rotation.All.FirstOrDefault(r => r.SavedSet.SequenceEqual(loaded)) is { } builtIn)
            return builtIn;

        return loaded.Length > 0 && loaded.All(skill => skill is >= Rotation.Fire and <= Rotation.Silver)
            ? Rotation.FromList(loaded) : null;
    }

    private static bool HasRules(object command)
    {
        // One array of rules per step, with a single "None" where there are none.
        if (command.GetType().GetProperty("UseRules")?.GetValue(command) is not IEnumerable steps)
            return true;

        foreach (object? step in steps)
        {
            if (step is not IEnumerable rules)
                return true;

            foreach (object? rule in rules)
            {
                if (rule is null
                    || rule.GetType().GetProperty("Rule")?.GetValue(rule)?.ToString() != "None"
                    || rule.GetType().GetProperty("ShouldSkip")?.GetValue(rule) is not false)
                    return true;
            }
        }

        return false;
    }

    public int SkillCount => Inner.SkillCount;
    public bool ResetOnTarget { get => Inner.ResetOnTarget; set => Inner.ResetOnTarget = value; }

    public (int, int) GetNextSkill()
    {
        // "Attack without target": leave picking one to the client.
        (int MapId, int Id, string Cell, string Name)? target = GetTargetIdentity();
        if (!_bot.Player.HasTarget || target is null)
            return Inner.GetNextSkill();

        _stop = false;
        if (_reset)
        {
            _reset = false;
            _runner.Reset();
        }

        _runTarget = target;
        // Windows rounds short sleeps up to about 15 ms otherwise, which adds to every shot.
        bool precise = OperatingSystem.IsWindows() && timeBeginPeriod(1) == 0;
        try
        {
            _runner.Run();
        }
        finally
        {
            _runTarget = null;
            if (precise)
                timeEndPeriod(1);
        }
        return (-1, -1); // nothing left for the client to cast
    }

    [DllImport("winmm.dll")]
    private static extern uint timeBeginPeriod(uint ms);

    [DllImport("winmm.dll")]
    private static extern uint timeEndPeriod(uint ms);

    private (int MapId, int Id, string Cell, string Name)? GetTargetIdentity()
    {
        Monster? target = _bot.Player.Target;
        return target is null ? null : (target.MapID, target.ID, target.Cell, target.Name);
    }

    private bool HasTargetChanged()
    {
        if (_runTarget is not { } expected)
            return false;

        (int MapId, int Id, string Cell, string Name)? current = GetTargetIdentity();
        return current is null || current.Value != expected;
    }

    public bool? ShouldUseSkill(int skillIndex, bool canUse) => Inner.ShouldUseSkill(skillIndex, canUse);

    public bool OnTargetReset()
    {
        bool reset = Inner.OnTargetReset();
        _reset |= reset;
        return reset;
    }

    public void OnPlayerDeath()
    {
        _reset = true;
        Inner.OnPlayerDeath();
    }

    public void Stop()
    {
        _stop = _reset = true;
        Inner.Stop();
    }

    public void Load(string file) => Inner.Load(file);
    public void Save(string file) => Inner.Save(file);

    long IGame.Now => Environment.TickCount64;
    void IGame.Sleep(int ms) => Thread.Sleep(ms);
    bool IGame.MustStop
    {
        get
        {
            bool targetChanged = HasTargetChanged();
            if (targetChanged)
                _reset = true;

            return _stop || _reset || targetChanged || IsPaused
                   || !ReferenceEquals(_bot.Skills.OverrideProvider, this)
                   || HoldFire(_bot) || !_bot.Player.HasTarget || !_bot.Player.Alive;
        }
    }
    int IGame.Mana => _bot.Player.Mana;
    double IGame.ManaCostFactor => _bot.Flash.GetGameObject<double>("world.myAvatar.dataLeaf.sta.$cmc", 1);
    bool IGame.HasEmptyAura => _bot.Self.HasAnyActiveAura(EmptyAuras);
    bool IGame.HasStanceAura => _bot.Self.HasAnyActiveAura(StanceAuras);
    int IGame.TemporalRifts => _bot.Self.GetAuraStacks("Temporal Rift");
    bool IGame.HasChaosRift => _bot.Self.GetAuraStacks("Chaos Rift") > 0;
    int IGame.RoundsFired => _bot.Self.GetAuraStacks("Bang");
    bool IGame.CanUse(int skill) => _bot.Skills.CanUseSkill(skill);
    bool IGame.Use(int skill) => _bot.Skills.UseSkill(skill);
    void IGame.PressFire() => _bot.Combat.ApproachTarget();
    bool IGame.FireLocked => _bot.Flash.GetGameObject<bool>("world.actions.active.0.lock");
    double IGame.LastUse(int skill) => _bot.Flash.GetGameObject<double>($"world.actions.active.{skill}.ts");
    double IGame.SinceUse(int skill) => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - ((IGame)this).LastUse(skill);
    double IGame.Haste => _bot.Flash.GetGameObject<double>("world.myAvatar.dataLeaf.sta.$tha");
    void IGame.Log(string message) => _bot.Log($"{ChronoFireLoopPlugin.LogTag} {message}");

    int IGame.GlobalCooldownLeft
    {
        get
        {
            double length = _bot.Flash.GetGameObject<double>("world.GCD");
            double started = _bot.Flash.GetGameObject<double>("world.GCDTS");
            return (int)Math.Clamp(length - (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - started), 0, 2000);
        }
    }

    private static PropertyInfo? _banking;
    private static bool _bankingLookedUp;

    /// <summary>Counter attacks, scripts that stop attacks, and VibeSkuffle's AC banking, which needs to leave combat.</summary>
    public static bool HoldFire(IScriptInterface bot)
    {
        if (bot.Combat.StopAttacking)
            return true;
        if (!_bankingLookedUp)
        {
            _banking = bot.Drops.GetType().GetProperty("BankingACDrops", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            _bankingLookedUp = true;
        }
        return _banking?.GetValue(null) is true;
    }
}
