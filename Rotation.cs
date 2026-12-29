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
/// A rotation the plugin plays itself. It takes over only when the loaded skill set has exactly the
/// skills in <see cref="SavedSet"/>, so a set the user has edited keeps running the normal way.
/// </summary>
internal sealed record Rotation(string Name, int[] SavedSet, Step[] Steps)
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
}
