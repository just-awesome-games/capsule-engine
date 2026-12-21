namespace Capsule.Bench.Logic.Entities;

/// <summary>
/// Three parts its library keys on one looping timeline: a body whose sprite plays on it, an eased arm and a lamp that
/// blends its tint and blinks. A channel and an event are read too.
/// </summary>
public sealed class Rig : Entity
{
    // Whole, fractional and above one. The carry and multi-tick steps both run.
    private static readonly float[] Speeds = [1f, 0.5f, 1.5f, 2.37f, 0.75f];

    private readonly Animator _animator;

    /// <summary>How many beats this rig has read.</summary>
    public int Beats { get; private set; }

    /// <summary>The glow channel's value.</summary>
    public float Glow { get; private set; }

    public Rig(Vector2 position, int index)
        : base(position)
    {
        Entity body = new(this) { Name = CapsuleAssets.Animations.RigAnim.Parts.Body };
        SpriteRenderer sprite = body.Add(new SpriteRenderer(CapsuleAssets.Sprites.DancerSheet.Frames.Dance0));
        body.Add(new SpriteAnimator(sprite));
        Entity arm = new(this) { Name = CapsuleAssets.Animations.RigAnim.Parts.Arm };
        arm.Add(new SpriteRenderer(CapsuleAssets.Sprites.DancerSheet.Frames.Dance2));
        Entity lamp = new(this) { Name = CapsuleAssets.Animations.RigAnim.Parts.Lamp };
        lamp.Add(new SpriteRenderer(CapsuleAssets.Sprites.DancerSheet.Frames.Dance1));

        _animator = Add(new Animator(CapsuleAssets.Animations.RigAnim.Library) { Speed = Speeds[index % Speeds.Length] });
        _animator.Bind(CapsuleAssets.Animations.RigAnim.Channels.Glow, glow => Glow = glow);

        // Started part-way through the loop. Key changes spread over every step.
        _animator.Play(CapsuleAssets.Animations.RigAnim.Clips.Sway, atTick: index % 48);
    }

    protected override void OnLateStep(in StepContext context)
    {
        if (_animator.Reached(CapsuleAssets.Animations.RigAnim.Events.Beat))
        {
            Beats++;
        }
    }
}
