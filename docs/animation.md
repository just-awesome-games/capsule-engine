# Animation

After this page you can play a sprite sheet's clips on an entity, key an entity's parts and values on one
timeline, and ease any value over time. Each
type's XML docs hold its rules.

Animation is simulation state counted in fixed steps. A clip, a tween and a timer mean the same at any
frame rate, and a headless test can assert on them. Capsule plays frames and values and eases numbers.
Which clip a state shows and what a value drives are the game's.

A duration typed `int` counts fixed steps and one typed `float` counts seconds
([determinism contract](architecture.md#determinism-contract)). `Countdown.Start(30)` is half a second at
the default rate.

| Need | Piece |
| --- | --- |
| Frames cut from a texture, and the clips played over them | A `*.sheet.json` sprite sheet |
| A clip playing on a sprite | `SpriteAnimator` on a `SpriteRenderer` |
| One clip, then another when it ends | `SpriteAnimator.Play(clip, then: next)` |
| A point or a collider the drawn frame places | `SpriteRenderer.Socket` and `SpriteRenderer.Box` |
| Whether the held frame carries a socket, such as to show what hangs on it | `SpriteRenderer.Carries` |
| One frame's box or socket from its pivot, such as to size a hitbox | `Sprite.Box` and `Sprite.Socket` |
| Another drawing of a sheet's frames, such as a hat | A `"variantOf"` sheet's `Variant`, set on `SpriteRenderer.Variant` |
| Layers showing the frame an animator plays | `new SpriteAnimator(avatar, hat)` |
| A moment in a clip, such as a sound cue | The sheet's `events`, read with `SpriteAnimator.Reached` |
| Parts of an entity keyed on one timeline, such as a door's panel and its lamp | A `*.anim.json` library played by `Animator` |
| A number keyed on that timeline, such as a shader's glow | A library's channel, heard through `Animator.Bind` |
| A timeline whose keys come from tuning or level data | A library made with `AnimationLibrary.Builder` |
| A moment on that timeline | The library's `events`, read with `Animator.Reached` |
| A value eased from where it stands to a target, such as a fade | `ValueTween<T>`, raising `Finished` |
| A progress eased from 0 to 1 over steps, looped or sought | `Tween`, with an `Ease` and a `LoopMode` |
| An ease applied to a progress of your own | `Easing.Apply` |
| A value or a colour over a normalised time | `Curve`, `Gradient` |
| A delay or a cooldown with no value to read | `Countdown` |
| Scripted beats that wait between them | A `Sequence` stepping a `Routine` |

## Sprite sheets

A sheet names one texture, the frames it cuts from it, and the clips played over those frames. The build
compiles `Sprites/door.sheet.json` into `CapsuleAssets.Sprites.DoorSheet`, with `Frames.Shut` a `Sprite`,
`Clips.Opening` a `SpriteClip`, `Events.Opened` an event's name, and `Sockets` and `Boxes` classes of
names. A misspelt frame or socket is a build error, and no sheet ships.

```json
{
  "formatVersion": 1,
  "texture": "textures/door.png",
  "events": [ { "name": "opened" } ],
  "frames": [
    { "name": "shut", "x": 0, "y": 0, "width": 16, "height": 32, "pivot": [8, 32] },
    { "name": "open", "x": 16, "y": 0, "width": 16, "height": 32, "pivot": [8, 32] }
  ],
  "clips": [
    { "name": "opening", "frames": [ { "frame": "shut", "ticks": 6 }, { "frame": "open", "ticks": 1, "events": ["opened"] } ] },
    { "name": "open", "loop": true, "frames": [ { "frame": "open", "ticks": 1 } ] }
  ]
}
```

A sheet may also declare `sockets` and `boxes`, named points and rects each frame sets. A socket or a box
belongs to the drawing. An event belongs to the clip entry, and the same frame played by another clip
raises none of it. Pivots, socket points and boxes are texels from the frame's top-left corner, and
`ticks` are fixed steps. A clip plays once and holds its last frame unless its entry sets `"loop": true`.

A frame that is another's mirror image cuts the same region and sets `"flipX": true` or `"flipY": true`, and
needs no texels of its own. Its pivot, sockets and boxes are measured on the frame as it draws, and a
renderer's `FlipX` or `FlipY` mirrors it again:

```json
{ "name": "left", "x": 0, "y": 0, "width": 16, "height": 16, "pivot": [8, 16] },
{ "name": "right", "x": 0, "y": 0, "width": 16, "height": 16, "pivot": [8, 16], "flipX": true }
```

The format's JSON Schema documents every field ([Editor completion](configuring-assets.md#editor-completion)).

## Playing a clip

```csharp
SpriteRenderer sprite = new(CapsuleAssets.Sprites.DoorSheet.Frames.Shut);
Add(sprite);
_animator = new SpriteAnimator(sprite);
Add(_animator);
_animator.Play(CapsuleAssets.Sprites.DoorSheet.Clips.Opening);
```

A step reads `_animator.Reached(CapsuleAssets.Sprites.DoorSheet.Events.Opened)` to play its sound on the
frame the door opens. A play can name the clip that follows, and the animator swaps to it on the step the first
finishes:

```csharp
_animator.Play(CapsuleAssets.Sprites.DoorSheet.Clips.Opening, then: CapsuleAssets.Sprites.DoorSheet.Clips.Open);
```

A component that ends with a clip subscribes to `Finished`, raised on the step a clip that doesn't loop ends. A clip
chained with `then:` hands over without raising it, and the clip after it raises it if that one ends:

```csharp
_animator.Finished += () => _burst.Visible = false;
```

A routine awaits the animator itself. It goes on inside the animator's step that meets the wait, before contacts
settle:

```csharp
_animator.Play(CapsuleAssets.Sprites.DoorSheet.Clips.Opening);
await _animator.UntilReached(CapsuleAssets.Sprites.DoorSheet.Events.Opened);
_doorway.Enabled = false;
await _animator.UntilFinished();
```

`Until(static animator => animator.FrameIndex == 3)` waits on any reading of the animator.

## Variants and layers

A sheet naming its base sheet in `"variantOf"` redraws each base frame from its own texture, and a frame
giving only its name draws nothing. A renderer draws its `Variant` while sockets and boxes stay the held
frame's. An animator writes every layer it is given:

```csharp
SpriteRenderer hat = new(avatar.Sprite) { Variant = CapsuleAssets.Sprites.AvatarHatSheet.Variant };
Add(hat);
_animator = new SpriteAnimator(avatar, hat);
```

## Animation libraries

A library keys the parts of an entity, and numbers called channels, on one timeline. The build compiles
`Animations/door.anim.json` into `CapsuleAssets.Animations.DoorAnim`, with `Library` an `AnimationLibrary`,
`Clips.Open` an `AnimationClip`, and `Parts`, `Channels` and `Events` classes of names. A misspelt part, frame,
clip, channel or event is a build error, and no library ships.

```json
{
  "formatVersion": 1,
  "sheet": "Sprites/door.sheet.json",
  "parts": [ { "name": "Panel", "position": [0, 0], "ease": "inOutSine" } ],
  "channels": [ { "name": "Glow" } ],
  "events": [ { "name": "Clunk" } ],
  "clips": [
    {
      "name": "Open",
      "duration": 24,
      "parts": [ {
        "name": "Panel",
        "position": [ { "at": 0, "value": [0, 0] }, { "at": 24, "value": [0, -32] } ],
        "sprite": [ { "at": 0, "clip": "opening" } ]
      } ],
      "channels": [ { "name": "Glow", "value": [ { "at": 0, "value": 0 }, { "at": 12, "value": 1, "ease": "step" } ] } ],
      "events": [ { "at": 24, "name": "Clunk" } ]
    }
  ]
}
```

A value at the top level is the rest pose, and the same property inside a clip is a list of keys. A key sits `at` a
tick from the clip's start, and its `ease` shapes the move to the next key: `"linear"` unless the key, its part or its
channel names another, or `"step"` to hold. Visibility, z-index, flips and sprites always step. A position or a scale
is `[x, y]`, a rotation is in degrees, and a tint is `"#rrggbb"` or `"#rrggbbaa"`. A sprite key shows a frame of the
sheet, or plays one of its clips on the library's timeline. `"self"` keys the animator's own entity, never its
transform. A clip that doesn't loop finishes on the step it shows tick `duration`. A looping clip's keys sit before
it, and its last key moves toward its first.

Code builds each part under the name the library gives it, then adds the animator:

```csharp
Entity panel = new(this) { Name = CapsuleAssets.Animations.DoorAnim.Parts.Panel };
SpriteRenderer sprite = panel.Add(new SpriteRenderer(CapsuleAssets.Sprites.DoorSheet.Frames.Shut));
panel.Add(new SpriteAnimator(sprite));
_animator = Add(new Animator(CapsuleAssets.Animations.DoorAnim.Library));
_animator.Bind(CapsuleAssets.Animations.DoorAnim.Channels.Glow, glow => _material.Set("Glow", glow));
```

```csharp
_animator.Play(CapsuleAssets.Animations.DoorAnim.Clips.Open);
await _animator.UntilFinished();
```

`Reached`, `UntilReached`, `UntilFinished`, `Finished`, `Paused` and `Speed` work as they do on `SpriteAnimator`,
and `Finish` spends the rest of a clip at once, as a skipped cutscene does. A play holds what its clip doesn't key. A
clip keys at tick 0 whatever it must not inherit from the clip before.

A timeline whose keys come from tuning or level data makes its library in code. `Hold` keeps a channel's value until
its next key, `Key` moves to the next by an ease, and `Clip` finds a clip by its name:

```csharp
AnimationLibrary.Builder builder = new AnimationLibrary.Builder().Channel("Lift");
builder.Clip("Nudge", tuning.RestTicks + tuning.LiftTicks, loop: true)
    .Hold("Lift", 0, 0f)
    .Hold("Lift", tuning.RestTicks, -tuning.Lift);
AnimationLibrary nudge = builder.Build();
_nudge = Add(new Animator(nudge));
_nudge.Bind("Lift", lift => _bar.Position = new Vector2(0f, lift));
_nudge.Play(nudge.Clip("Nudge"));
```

## Tweens and timers

A `ValueTween<T>` on an entity eases a `float`, `Vector2`, `Vector4` or `ColorRgba` from where it stands to a
target and hands each value to a setter. It steps late, and a run a press starts shows its first tick on that press's
step. A position that meets contacts eases with a `Tween` its entity steps instead. It raises `Finished` on the step it
lands:

```csharp
_fade = Add(new ValueTween<float>(alpha => _panel.Tint = ColorRgba.White with { A = (byte)(alpha * 255f) }));
_fade.Finished += Arrived;
```

```csharp
_fade.To(1f, 12, Ease.OutCubic);
```

Values that move together on a timeline are one clip of a library. A run that follows another starts from `Finished`,
or from a routine that awaits `Wait.Until(_fade, static fade => !fade.IsRunning)`.

Nothing raises a completion signal for a `Tween`, a `Countdown` or a `Sequence`. The owner that steps one
reads `JustFinished`, `IsFinished` or `IsRunning` in its step:

```csharp
_slide.Start(20, Ease.OutCubic);
```

```csharp
_slide.Step();
Position = DeterministicMath.Lerp(_hiddenAt, _shownAt, _slide.Value);
```

A `Sequence` runs a routine, and its owner steps it the same way. An entity or component makes its sequences with
`CreateSequence()` in its constructor, and each stops as its owner leaves the scene, after `OnRemovedFromScene`
returns. That hook can still read `IsRunning` to undo what the routine set. `CAP111` refuses `new Sequence()` in an
entity or component. A scene and a plain class make theirs with `new` and stop them themselves. A routine is an
`async` method that returns `Routine` and awaits `Wait` values:

```csharp
_showDoor = CreateSequence();
```

```csharp
_showDoor.Start(ShowDoor(avatar));

private async Routine ShowDoor(Entity followed)
{
    Scene.Camera.Follow(_door);
    await Wait.Ticks(40);
    _door.Opening = true;
    await Wait.Until(_door, static door => door.IsOpen);
    Scene.Camera.Follow(followed);
}
```

A routine can await another: `await Walk(north);` runs `Walk` to its end before the next line. It awaits nothing
else. A `Task` would resume outside the step, and `CAP103` refuses it.

A routine has no `StepContext`. A beat that moves its entity steps it each tick by `Scene.StepSeconds`, the length of
the step running now.

An optimized build pools routine calls by method. A method's pool grows only when more of its calls are live than
ever before, and a call goes back when its routine ends or its sequence stops. A pooled entity then starts its behaviour as a routine on every spawn and allocates nothing. A
debug build allocates on each call. A `Wait.Until` given its state and a `static` lambda, as above, allocates nothing. A lambda that captures anything allocates each time its `await` runs.

`Stop` abandons the routine where it stands. Its `finally` blocks do not run, and the owner undoes what it set.
