namespace Skua.Plugin.ChronoFireLoop;

/// <summary>What the runner needs from the game. Times are in milliseconds.</summary>
internal interface IGame
{
    long Now { get; }
    void Sleep(int ms);
    /// <summary>The bot stopped, paused, lost its target, must hold fire, and so on.</summary>
    bool MustStop { get; }
    int Mana { get; }
    /// <summary>What the game multiplies mana costs by: 1 normally, about 50 on an empty cylinder.</summary>
    double ManaCostFactor { get; }
    bool HasEmptyAura { get; }
    bool HasStanceAura { get; }
    int TemporalRifts { get; }
    bool HasChaosRift { get; }
    /// <summary>Bang stacks: rounds fired from the current cylinder.</summary>
    int RoundsFired { get; }
    int GlobalCooldownLeft { get; }
    bool CanUse(int skill);
    bool Use(int skill);
    /// <summary>Same as pressing 1. Unlike <see cref="Use"/>, Skua does not hold it back during the global cooldown.</summary>
    void PressFire();
    bool FireLocked { get; }
    /// <summary>
    /// Makes the game refuse Fire! while the runner isn't pressing it. Skua's attack call presses 1 every time a
    /// script uses it, which would empty the cylinder in the middle of a combo.
    /// </summary>
    void HoldFireKey(bool hold);
    /// <summary>When the game last used the skill. It is put back if the server refuses the skill.</summary>
    double LastUse(int skill);
    /// <summary>Time since the game last used the skill, on the game's own clock.</summary>
    double SinceUse(int skill);
    /// <summary>Haste as the game counts it for cooldowns: 0.25 is 25% shorter, 0.5 is the cap.</summary>
    double Haste { get; }
    void Log(string message);
}

/// <summary>Plays a <see cref="Rotation"/> on Skua's skill thread.</summary>
internal sealed class RotationRunner(IGame game, Rotation rotation)
{
    private const int FireMana = 15, FmjMana = 5;
    private const int StanceMs = 2000;
    private const int CylinderSize = 6;
    private const int FireCooldownMs = 200;
    private const int Tick = 5;
    private const int LongWaitMs = 6500; // Reload and Silver Bullet take 6 s without haste
    // Mana reads 0 until the server answers a Reload, so don't call the cylinder empty right after one.
    private const int ReloadGraceMs = 1500;
    private const int RestartAfterIdleMs = 5000;

    private int _step;
    private int _fired;
    private long _lastActive = long.MinValue / 2;
    private long _reloadedAt = long.MinValue / 2;
    private bool _silverUsed;
    private bool _shotSinceReload;
    private bool _stanceExpected;
    private int _shotsAtReload;
    private bool _starting = true;
    private bool _blockStart = true;
    private bool _prepareNext;
    private int _spamFmj;
    private bool _holdLogged;
    private long _silverAt;
    private bool _keyFree;
    private bool _spamming;

    private double _fireTs = double.NaN;
    private int _shots;
    private int _misses;
    private bool _ignoreHaste;

    private bool _pressWorks;
    private int _pressMisses;
    private bool PressFailed => !_pressWorks && _pressMisses >= 4;

    public void Reset()
    {
        _step = 0;
        _fired = _spamFmj = 0;
        _spamming = false;
        _starting = _blockStart = true;
    }

    /// <summary>Runs until something interrupts it or there is a global cooldown to sit out with nothing to fire.</summary>
    public void Run()
    {
        if (game.Now - _lastActive > RestartAfterIdleMs)
            Reset();
        // It normally follows the first Silver Bullet within the same run, so something came in between.
        if (rotation.Steps[_step].Kind == StepKind.SilverBulletAgain)
            Advance();
        TrackShots();
        if (!game.MustStop)
            HoldKey(true);

        while (!game.MustStop)
        {
            Step step = rotation.Steps[_step];
            // In your own list, the 4s and 1s that meet Gunslinger Stance become free spam.
            _spamming |= rotation.Custom && IsFmjOrFire(step) && InStance;
            bool done = _spamming ? SpamInsteadOfList() : Execute(step);
            _lastActive = game.Now;
            if (!done)
            {
                if (game.MustStop)
                    return; // carry on with the same step next time
                game.Log($"{rotation.Name}: step {_step + 1} ({step.Kind} {step.Value}) was not possible, moving on ({State}).");
            }
            _starting = false;
            _blockStart = !UsesRound(step);
            Advance();
            if (step.Kind == StepKind.Skill && rotation.Steps[_step].Kind == StepKind.Skill)
                return;
        }
    }

    private void Advance()
    {
        _step = (_step + 1) % rotation.Steps.Length;
        _fired = _spamFmj = 0;
        _holdLogged = _spamming = false;
    }

    private static bool IsFmjOrFire(Step step) => step.Kind == StepKind.Fire || step is { Kind: StepKind.Skill, Value: Rotation.Fmj };

    /// <summary>Plays the 4s and 1s from here to the next other skill as spam, and leaves the last of them as the current step.</summary>
    private bool SpamInsteadOfList()
    {
        int steps = 0, fmj = 0;
        for (Step step = rotation.Steps[_step]; steps < rotation.Steps.Length && IsFmjOrFire(step);
             step = rotation.Steps[(_step + ++steps) % rotation.Steps.Length])
        {
            if (step.Kind == StepKind.Skill)
                fmj++;
        }
        if (!Spam(fmj))
            return false;
        _step = (_step + steps - 1) % rotation.Steps.Length;
        return true;
    }

    private bool Execute(Step step) => step.Kind switch
    {
        StepKind.Fire => FireShots(step.Value, step.KeepRounds),
        StepKind.SilverBulletIfReady => SilverBulletIfReady(),
        StepKind.SilverBulletAtFourRifts => SilverBulletAtFourRifts(),
        StepKind.SilverBulletAgain => WaitFor(() => game.CanUse(Rotation.Silver), LongWaitMs) && Cast(Rotation.Silver, 1000),
        StepKind.Spam => Spam(step.Value),
        _ => step.Value is Rotation.Fmj or Rotation.Tracer ? LoadAndFire(step.Value) :
             step.Stance ? ReloadIntoStance() : CastListed(step.Value)
    };

    private bool CastListed(int skill)
    {
        // The client may have pressed the first key itself just before the plugin took over.
        if (_starting && rotation.Custom && game.SinceUse(skill) < 1500)
            return Used(skill, _shots, game.TemporalRifts);
        return Cast(skill, LongWaitMs);
    }

    private bool InStance => game.Now - _reloadedAt < StanceMs && (_stanceExpected || game.HasStanceAura);

    /// <summary>FMJ or Tracer: both need a round left in the cylinder.</summary>
    private bool LoadAndFire(int skill)
    {
        // The client may have pressed the first key itself just before the plugin took over.
        if (_starting && game.SinceUse(skill) < 1500)
        {
            _shotSinceReload = true;
            _prepareNext = true;
            return true;
        }
        if (_blockStart || _prepareNext)
        {
            _prepareNext = false;
            PrepareStanceBlock();
        }

        while (!game.MustStop)
        {
            if (IsEmpty(FmjMana))
            {
                // Out of rounds part-way through a cylinder: the next Reload or Silver Bullet deals with it.
                if (_shotSinceReload && !_silverUsed && rotation.HasReloadOrSilver)
                    return true;
                if (!Cast(Rotation.Reload, LongWaitMs))
                    return false;
            }
            if (Cast(skill, 4000)) // Tracer takes 3 s without haste
                return true;
            if (!IsEmpty(FmjMana))
                return false;
        }
        return false;
    }

    private bool SilverBulletIfReady()
    {
        long until = game.Now + game.GlobalCooldownLeft + 60;
        while (!game.MustStop && !game.CanUse(Rotation.Silver))
        {
            if (game.Now >= until)
                return true;
            game.Sleep(Tick);
        }
        return !game.MustStop && Cast(Rotation.Silver, 500);
    }

    private bool SilverBulletAtFourRifts()
    {
        return TopUpRifts("5") && !game.MustStop && Cast(Rotation.Silver, LongWaitMs);
    }

    private bool ReloadIntoStance()
    {
        if (!TopUpRifts("2"))
            return false;

        // The rounds that are left would be thrown away, and firing them doesn't delay the Reload.
        return !game.MustStop && Cast(Rotation.Reload, LongWaitMs, useUpRounds: true);
    }

    private void HoldKey(bool hold)
    {
        _keyFree = !hold;
        game.HoldFireKey(hold);
    }

    /// <summary>Shots are free in Gunslinger Stance, so the key stays free for all of it: blocking it around every shot only costs time.</summary>
    private void HoldKeyAgain()
    {
        if (_keyFree && !InStance)
            HoldKey(true);
    }

    private void Wait()
    {
        HoldKeyAgain();
        game.Sleep(Tick);
    }

    /// <summary>A 4 can go missing: refused by the server, or no round left for it. Make up for it before key <paramref name="next"/>.</summary>
    private bool TopUpRifts(string next)
    {
        int previousRifts = game.TemporalRifts;
        for (int extra = 0; extra < 3; extra++)
        {
            if (FourRifts())
                return true;

            int rifts = game.TemporalRifts;
            if (rifts >= 4)
                return true;

            // Allow the first attempt even when the fight starts at zero Rifts. After an attempt,
            // stop if it did not add a Rift; Chaos Rift blocks new Rifts until Silver Bullet clears it.
            if (game.HasChaosRift || game.MustStop || (extra > 0 && rifts <= previousRifts))
                return false;

            previousRifts = rifts;
            bool empty = IsEmpty(FmjMana);
            if (!_holdLogged)
                game.Log($"{rotation.Name}: holding {next} at {rifts} Temporal Rift, using {(empty ? "2 then 4" : "4")} first ({State}).");
            _holdLogged = true;
            if ((empty && !Cast(Rotation.Reload, LongWaitMs)) || !Cast(Rotation.Fmj, 3000))
                return false;
        }

        // Never let the caller use Silver Bullet or reload into Stance unless the required stacks registered.
        return FourRifts();
    }

    private string State => $"rounds fired {game.RoundsFired}, mana {game.Mana}, cost x{game.ManaCostFactor:0.##}, Temporal Rift {game.TemporalRifts}";

    private static bool UsesRound(Step step) => step is { Kind: StepKind.Skill, Value: Rotation.Fmj or Rotation.Tracer };

    /// <summary>
    /// The 4s that build Gunslinger Stance need enough rounds and mana. Skua presses 1 whenever it picks a target,
    /// so some may be gone already; if they won't all fit, reload first.
    /// </summary>
    private void PrepareStanceBlock()
    {
        int casts = 0, next = _step, looked = 0;
        // Shots that keep rounds for the 4s give way to them, so they don't count.
        while (looked++ < rotation.Steps.Length && (UsesRound(rotation.Steps[next]) || rotation.Steps[next].KeepRounds > 0))
        {
            if (UsesRound(rotation.Steps[next]))
                casts++;
            next = (next + 1) % rotation.Steps.Length;
        }
        if (!rotation.Steps[next].Stance || game.Now - _reloadedAt < ReloadGraceMs)
            return;

        casts = Math.Min(casts, 5); // more than a full mana bar pays for
        WaitFor(() => !game.FireLocked, 400); // let the last shot count
        bool fits = game.RoundsFired + casts <= CylinderSize
                    && game.Mana >= (casts - 1) * (FmjMana + FireMana) + FmjMana
                    && !IsEmpty(FmjMana);
        if (!fits && game.TemporalRifts < 4)
            Cast(Rotation.Reload, LongWaitMs, useUpRounds: true);
    }

    /// <summary>The last 4 shows up once the server answers. 5 has to sit out the global cooldown anyway, so use that time.</summary>
    private bool FourRifts() => WaitFor(() => game.TemporalRifts >= 4, Math.Max(game.GlobalCooldownLeft, 150));

    /// <summary>Waits for the skill, uses it and checks that the game really did.</summary>
    /// <param name="useUpRounds">Fire what is left in the cylinder while waiting.</param>
    private bool Cast(int skill, int timeout, bool useUpRounds = false)
    {
        long deadline = game.Now + timeout;
        while (!game.MustStop && game.Now < deadline)
        {
            if (game.CanUse(skill) && TryCast(skill))
                return true;
            // Shots are free in Gunslinger Stance, so don't waste it waiting for the global cooldown.
            if (useUpRounds || (skill == Rotation.Fmj && InStance && !rotation.Steps[_step].NoShotsBefore))
                TryFire();
            // The last round can go while waiting; the caller knows what to do about it.
            if (skill is Rotation.Fmj or Rotation.Tracer && !InStance && IsEmpty(FmjMana))
                return false;
            Wait();
        }
        return false;
    }

    private bool TryCast(int skill)
    {
        double before = game.LastUse(skill);
        TrackShots();
        int shots = _shots;
        int rifts = rotation.Custom && skill == Rotation.Reload ? game.TemporalRifts : 0;
        // These skills fire a round of their own, so the key has to be free until that has happened.
        bool fires = skill != Rotation.Reload;
        if (fires)
            HoldKey(false);
        try
        {
            // Once sent it counts, even if the target dies in the meantime.
            return game.Use(skill) && WaitFor(() => game.LastUse(skill) - before >= 100, 200, untilStopped: false) && Used(skill, shots, rifts);
        }
        finally
        {
            HoldKeyAgain();
        }
    }

    private bool Used(int skill, int shots, int rifts)
    {
        if (skill == Rotation.Reload)
        {
            _reloadedAt = game.Now;
            _silverUsed = _shotSinceReload = _ignoreHaste = false;
            _misses = 0;
            _shotsAtReload = _shots;
            // A built-in rotation knows where its stance is; in your own list it depends on the Rifts at that moment.
            _stanceExpected = rotation.Custom ? rifts >= 4
                : rotation.Steps[_step] is { Kind: StepKind.Skill, Value: Rotation.Reload, Stance: true };
            return true;
        }

        // The game adds a Fire! of its own to these skills. Let it register now, so it isn't counted
        // as one of the shots that follow.
        WaitFor(() => { TrackShots(); return _shots > shots; }, 60, untilStopped: false);
        _shotSinceReload = true;
        if (skill == Rotation.Silver)
        {
            _silverUsed = true;
            _silverAt = game.Now;
        }
        return true;
    }

    private bool FireShots(int count, int keepRounds)
    {
        // Nothing else in the list would refill the cylinder.
        if (!rotation.HasReload && IsEmpty(FireMana) && !Cast(Rotation.Reload, LongWaitMs))
            return false;

        long deadline = game.Now + 2000 + count * 400;
        int start = _shots - _fired;
        while (!game.MustStop)
        {
            TrackShots();
            _fired = Math.Max(0, _shots - start);
            if (_fired >= count || IsEmpty(FireMana))
                return true;
            if (keepRounds > 0 && Math.Max(_shots - _shotsAtReload, game.RoundsFired) >= CylinderSize - keepRounds)
                return true;
            if (game.Now >= deadline)
                return false;
            TryFire();
            Wait();
        }
        return false;
    }

    /// <summary>4 whenever it is ready and 1 in between, until the mana runs out.</summary>
    private bool Spam(int fmjWanted)
    {
        long deadline = game.Now + fmjWanted * 1500 + 3000;
        int counted = _shots; // rounds only leave the cylinder once the stance is over
        while (!game.MustStop)
        {
            TrackShots();
            bool stance = InStance;
            if (stance)
                counted = _shots;
            // Another FMJ is only worth waiting for if there is mana for its shot too. A list with only 1s here gets only 1s.
            int fmjLeft = fmjWanted == 0 ? 0 : Math.Max(fmjWanted - _spamFmj, stance || CanPay(FmjMana + FireMana) ? 1 : 0);
            if ((!stance && IsEmpty(fmjLeft > 0 ? FmjMana : FireMana)) || game.Now >= deadline)
                return true;

            if (fmjLeft > 0 && game.CanUse(Rotation.Fmj))
            {
                if (TryCast(Rotation.Fmj))
                    _spamFmj++;
            }
            // Keep the rounds the other FMJ need.
            else if (stance || Math.Max(_shots - counted, game.RoundsFired) < CylinderSize - fmjLeft)
            {
                TryFire();
            }
            Wait();
        }
        return false;
    }

    private double FireCooldown => Math.Round(FireCooldownMs * (_ignoreHaste ? 1 : 1 - Math.Clamp(game.Haste, -1, 0.5)));

    /// <summary>Fires one shot if the last one is out of the way.</summary>
    private void TryFire()
    {
        if (!CanPay(FireMana) || game.FireLocked || game.SinceUse(Rotation.Fire) < FireCooldown)
            return;

        int shots = _shots;
        if (PressFailed && !game.CanUse(Rotation.Fire))
            return;

        bool fired;
        HoldKey(false);
        try
        {
            if (PressFailed)
                game.Use(Rotation.Fire);
            else
                game.PressFire();
            fired = WaitFor(() => { TrackShots(); return _shots > shots; }, _pressWorks ? 40 : 150);
        }
        finally
        {
            HoldKeyAgain();
        }
        _shotSinceReload |= fired;
        // The target died first: that says nothing about whether pressing works.
        if (!fired && game.MustStop)
            return;
        // Several refusals in a row: the game may not be applying haste here, so use the full cooldown until the next Reload.
        _misses = fired ? 0 : _misses + 1;
        _ignoreHaste |= _misses >= 3;
        if (PressFailed || _pressWorks)
            return;
        if (fired)
        {
            _pressWorks = true;
            game.Log("Fire! can be used during the global cooldown.");
        }
        else if (++_pressMisses >= 4)
        {
            game.Log("Fire! did not respond during the global cooldown; firing between cooldowns instead (slower).");
        }
    }

    /// <summary>
    /// Counts Fire! by its last-use time: a jump forward is a shot, a jump back is one the server refused.
    /// (The game also nudges it by ~20 ms when the server answers.)
    /// </summary>
    private void TrackShots()
    {
        double ts = game.LastUse(Rotation.Fire);
        if (!double.IsNaN(_fireTs))
        {
            if (ts - _fireTs >= 60)
                _shots++;
            else if (ts - _fireTs <= -60)
                _shots--;
        }
        _fireTs = ts;
    }

    private bool CanPay(int mana) => game.Mana >= Math.Round(mana * game.ManaCostFactor);

    private bool IsEmpty(int manaNeeded)
    {
        // Reloaded some other way since: mana and its cost only recover with a Reload.
        if (_silverUsed && game.Now - _silverAt > ReloadGraceMs && CanPay(FireMana) && !game.HasEmptyAura)
            _silverUsed = false;
        if (_silverUsed)
            return true;
        if (game.Now - _reloadedAt < ReloadGraceMs)
            return false;
        return !CanPay(manaNeeded) || game.HasEmptyAura;
    }

    private bool WaitFor(Func<bool> condition, int timeout, bool untilStopped = true)
    {
        long deadline = game.Now + timeout;
        while (!condition())
        {
            if (game.Now >= deadline || (untilStopped && game.MustStop))
                return false;
            game.Sleep(Tick);
        }
        return true;
    }
}
