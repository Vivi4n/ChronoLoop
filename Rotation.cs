namespace Skua.Plugin.ChronoFireLoop;

internal enum StepKind
{
    /// <summary>Use the skill in <see cref="Step.Value"/>.</summary>
    Skill,
    /// <summary>Fire <see cref="Step.Value"/> shots, or until the cylinder is empty.</summary>
    Fire,
    /// <summary>Silver Bullet if it is off cooldown, otherwise move on ("2 or 52"). It also clears Chaos Rift, which blocks new Temporal Rifts.</summary>
    SilverBulletIfReady,
    /// <summary>Silver Bullet, but only once there are 4 Temporal Rifts.</summary>
    SilverBulletAtFourRifts,
    /// <summary>FMJ whenever it is ready and Fire! in between until the mana runs out, with at least <see cref="Step.Value"/> FMJ if they fit.</summary>
    Spam,
    /// <summary>
    /// A second Silver Bullet without reloading, as soon as it is off cooldown. It still counts the damage of the last 10 seconds.
    /// Skipped when the fight was interrupted, so a new target isn't spent waiting for it.
    /// </summary>
    SilverBulletAgain
}

/// <param name="KeepRounds">For <see cref="StepKind.Fire"/>: rounds to leave in the cylinder for the FMJ that follow.</param>
/// <param name="NoShotsBefore">Don't fire while waiting for this skill, even in Gunslinger Stance.</param>
/// <param name="Stance">This Reload follows 4 Temporal Rifts, so it starts Gunslinger Stance.</param>
internal readonly record struct Step(StepKind Kind, int Value = 0, bool Stance = false, int KeepRounds = 0, bool NoShotsBefore = false);

/// <summary>
/// A rotation the plugin plays itself: one of the built-in ones when the loaded skill set has exactly the skills in
/// <see cref="SavedSet"/>, or one made from the user's own list (<see cref="FromList"/>).
/// </summary>
/// <param name="Custom">Made from the user's own list.</param>
internal sealed record Rotation(string Name, int[] SavedSet, Step[] Steps, bool Custom = false)
{
    // Skua skill numbers: one less than the key in game.
    public const int Fire = 0, Reload = 1, Tracer = 2, Fmj = 3, Silver = 4;

    private static readonly Step F = new(StepKind.Skill, Fmj);
    private static readonly Step R = new(StepKind.Skill, Reload);
    private static readonly Step StanceReload = new(StepKind.Skill, Reload, Stance: true);
    private static readonly Step S = new(StepKind.Skill, Silver);
    private static readonly Step T = new(StepKind.Skill, Tracer);
    private static readonly Step Spam = new(StepKind.Spam, 3);
    private static Step Shots(int count) => new(StepKind.Fire, count);

    /// <summary>Keys: 34444-2-(4 and 1 as fast as they go)-2-441144-5, then Reload because Silver Bullet empties the cylinder.</summary>
    public static readonly Rotation Ultra = new("Ultra",
        [2,3,3,3,3,1, 3,0,0,3,0,0,3,0,0, 1, 3,3,0,0,3,3,4,1],
        [T, F, F, F, F, StanceReload, Spam, R, F, F, Shots(2) with { KeepRounds = 2 }, F, F, new(StepKind.SilverBulletAtFourRifts), R]);

    /// <summary>Keys: 44442-(4 and 1 as fast as they go)-(2 or 52)-4411445, then Reload because Silver Bullet empties the cylinder.</summary>
    public static readonly Rotation Atk = new("Atk",
        [3,3,3,3,1, 3,0,0,0,3,0,0,0,3,0,0,0, 4,1, 3,3,0,0,3,3,4,1],
        [F, F, F, F, StanceReload, Spam, new(StepKind.SilverBulletIfReady), R, F, F, Shots(2) with { KeepRounds = 2 }, F, F, new(StepKind.SilverBulletAtFourRifts), R]);

    /// <summary>Keys: 34444-2-411411411 (4 and 1 as fast as they go)-5-2</summary>
    public static readonly Rotation Def = new("Def",
        [2,3,3,3,3,1, 3,0,0,3,0,0,3,0,0, 4,1],
        [T, F, F, F, F, StanceReload, Spam, S, R]);

    /// <summary>
    /// Keys: 441144-2-4-(4 and 1 as fast as they go)-5-wait-5-2. Opening Gunslinger Stance with a 4 builds Temporal Rift and Chaos
    /// Rift together; the first 5 uses up one set and the second 5, without a Reload in between, the other.
    /// </summary>
    public static readonly Rotation Dodge = new("Dodge",
        [3,3,0,0,3,3,1, 3,0,0,3,0,0,3,0,0,3, 4,4,1],
        [F, F, Shots(2) with { KeepRounds = 2 }, F, F, StanceReload, F with { NoShotsBefore = true }, Spam, S, new(StepKind.SilverBulletAgain), R]);

    public static readonly Rotation[] All = [Ultra, Atk, Def, Dodge];

    public bool HasReload { get; } = Steps.Any(IsReload);
    /// <summary>Some step deals with an empty cylinder: Reload, or Silver Bullet, which doesn't need a round.</summary>
    public bool HasReloadOrSilver { get; } = Steps.Any(step => IsReload(step) || IsSilver(step));

    /// <summary>Plays the user's own list in its order. What only makes sense during the fight, such as whether Gunslinger Stance is up, is left to the runner.</summary>
    public static Rotation FromList(int[] skills)
    {
        List<Step> steps = [];
        foreach (int skill in skills)
        {
            if (skill == Fire && steps.Count > 0 && steps[^1].Kind == StepKind.Fire)
                steps[^1] = Shots(steps[^1].Value + 1);
            else if (skill == Fire)
                steps.Add(Shots(1));
            else if (skill == Silver && steps.Count > 0 && IsSilver(steps[^1]))
                steps.Add(new(StepKind.SilverBulletAgain));
            else
                steps.Add(new(StepKind.Skill, skill));
        }

        for (int i = 0; i < steps.Count; i++)
        {
            if (IsReload(steps[i]))
                steps[i] = steps[i] with { Stance = LoadsFrom(i, -1) >= 4 };
            else if (steps[i].Kind == StepKind.Fire)
                steps[i] = steps[i] with { KeepRounds = Math.Min(LoadsFrom(i, 1), 6) };
        }
        return new Rotation("Your own", skills, [.. steps], Custom: true);

        // Tracer and FMJ steps between this one and the nearest Reload or Silver Bullet; the list repeats, so it wraps around.
        int LoadsFrom(int start, int direction)
        {
            int loads = 0;
            for (int n = 1; n < steps.Count; n++)
            {
                Step step = steps[(start + direction * n + n * steps.Count) % steps.Count];
                if (IsReload(step) || IsSilver(step))
                    break;
                if (step is { Kind: StepKind.Skill, Value: Tracer or Fmj })
                    loads++;
            }
            return loads;
        }
    }

    private static bool IsReload(Step step) => step is { Kind: StepKind.Skill, Value: Reload };

    private static bool IsSilver(Step step) => step is { Kind: StepKind.Skill, Value: Silver }
        or { Kind: StepKind.SilverBulletIfReady or StepKind.SilverBulletAtFourRifts or StepKind.SilverBulletAgain };
}
