# Rendering

After this page you can put sprites, rects and text on screen, frame them with a camera, and control
what draws over what. Each type's XML docs hold its rules.

An entity looks like the renderer components it holds. A camera places the world layer, and the screen
layer draws over it in canvas pixels. Capsule draws sprites, flat rects and polygons, text, particles, tile
maps and lights. What a game's world looks like is the game's.

| Need | Piece |
| --- | --- |
| A fixed pixel resolution | `EngineBuilder.WithRenderResolution` and `WithPixelPerfect` |
| What part of the world shows | `Camera` |
| Hiding, fading or flashing | `Visible`, `Tint` and `Flash` on `Entity`, `Visible` and `Color` on a renderer |
| What draws over what | `ZIndex`, `Scene.YSort`, and `ScreenEntity` for the screen layer |
| An interface panel the world draws over | `ScreenEntity.SortsWithWorld` |
| A layer that scrolls slower than the world | `Entity.ScrollFactor`, and `Entity.ScrollOffset` to shift one that cannot move |
| Light in a dark scene | `Scene.Ambient`, `PointLight`, `PolygonLight`, `ParticleEmitter.Light`, `Entity.Unlit` and `Scene.Unlit` |
| A reaction to coming on screen | `VisibleOnScreenNotifier2D` |
| The next frame built while the GPU draws the last | `EngineBuilder.WithFramesInFlight` |

Animation is [`animation.md`](animation.md), your own shader is [`shaders.md`](shaders.md), and
menus and panels are [`ui.md`](ui.md).

## The surface, the canvas and the camera

| Span | Set by | What it is |
| --- | --- | --- |
| Render surface | `EngineBuilder.WithRenderResolution(width, height)` | A fixed pixel surface, letterboxed into the window. Absent, the frame is drawn at window size. |
| Canvas | `EngineBuilder.WithCanvas(width, height)`, or `Run.Canvas` during the run | The screen layer's extent in canvas pixels. Defaults to the render surface, then to the window size. |
| Viewport | `Camera.ViewportSize` | World units the camera spans. A sprite draws one texel per world unit. `Camera.Fit` answers an output of another aspect ratio. |

A pixel-art game declares one render surface drawn pixel-perfect, and lets the canvas follow the surface.
The interface is then drawn in the same pixels as the world. `WithPixelPerfect` snaps every sprite to the
surface's pixels and presents the surface in crisp, even blocks:

```csharp
return CapsuleBoot.Configure("My Game")
    .WithCommandLine(args)
    .WithRenderResolution(320, 180)
    .WithPixelPerfect()
    .RunScene<PlayField>();
```

A window is rarely a whole multiple of the surface, and by default the surface fills it at the scale that fits.
`Display.IntegerScaling` shows it at the largest whole-number scale that fits instead, centred with bars. It is a
player's choice: a settings screen sets it on `Run.Display`, and `WithIntegerScaling` starts it on.

A pixel-perfect frame draws every sprite on whole surface pixels. Each frame places a sprite where it sits at that
frame's fraction of the step and rounds its offset from its layer's unsnapped corner once. It lands within about half a
pixel of its true place at any frame rate. A sprite holding a fixed offset in surface pixels from the camera holds its
pixel, and one moving one way across the view never steps back. Things on the world's pixel grid a whole number of pixels apart, such as tiles, move as one. Attach a sprite's
parts at whole-pixel offsets: parts at fractional offsets can part by a pixel as the camera moves. A frame drawn at a step's end shows that step, as a capture does.

How a texture is filtered is the texture's own setting, linear unless its config says otherwise. The same
game samples every texture by the nearest texel from its root `Assets/.config.json`
([`configuring-assets.md`](configuring-assets.md)):

```json
{ "texture": { "sampling": "point" } }
```

## The camera

A scene sets its camera in its constructor, or a document's `camera` object installs the camera its
`type` names. A camera follows a subject inside bounds at a zoom:

```csharp
public PlayField()
{
    Avatar avatar = new(new Vector2(160f, 90f));
    Add(avatar);

    Camera = new Camera { ViewportSize = new Vector2(320f, 180f), Zoom = 2f, Bounds = new Rect(Vector2.Zero, new Vector2(960f, 540f)) };
    Camera.Follow(avatar);
}
```

| Need | Member |
| --- | --- |
| Slack before the camera moves, or an aim off the subject | `Deadzone`, `FollowOffset` |
| A pan rather than a cut when the subject's position jumps | `MaxFollowSpeed` |
| A change of bounds that glides | `SetBounds` with a `BoundsTransition` |
| A push the game owns, such as a recoil | `Offset` |
| A shake, or one shaped per call | `Shake`, with a `CameraShake` |
| A cut with no glide | `Teleport` |

A player's screen shake setting writes `Run.Display.ShakeStrength`, which scales every camera's shake
from the next step. A shake moves `VisibleRegion` with the picture, and so what counts as on screen. A
camera whose play must not change with that setting sets `ShakeMovesVisibleRegion` to false and shakes
only the picture.

## Renderers

Each renderer carries a `Color` and a `ZIndex` of its own within the entity's band, and all but the two
polygons an `Offset` from the entity's position. A sprite's pivot is its region's top-left texel unless one
is given. Pass the centre for a sprite that turns or flips in place.

| Renderer | Draws |
| --- | --- |
| `SpriteRenderer` | One `Sprite`, or that sprite tiled across `Tiling`. |
| `ColorRect` | A flat rect of `Size`. |
| `ColorPolygon` | A flat convex polygon through the points `SetPoints` gives, which can shape a `PolygonCollider2D` too. |
| `Label` | A run of a `BitmapFont`, wrapped and aligned inside `Size`. |
| `NineSlice` | A sprite stretched to `Size` with its corners kept. |
| `ParticleEmitter` | A fixed pool of sprite particles stepped on the fixed tick. |
| `PointLight` | Light in the shape of a sprite, a soft disc unless given one. |
| `PolygonLight` | Light in a flat convex polygon, such as a beam's cone. |

A `SpriteRenderer` draws a share of its frame through `FillAmount`, grown in whole texels from the
`FillOrigin` edge, or outwards from the middle of one axis, for a gauge or a stroke that wipes in. The kept
texels draw where the whole frame draws them, and the renderer's flips mirror the fill with the art. A finite
`Tiling` fills as one run, and an axis tiled without bound ignores the fill. `Bounds`, a screen rect's fit,
sockets and boxes read the whole frame:

```csharp
stroke.FillOrigin = FillOrigin.Bottom;
stroke.FillAmount = _wipe.Value;
```

A game that needs geometry no renderer draws subclasses `Renderer` and writes sprite, polygon and line
intents into the `FrameView` it is handed. When `Draw` runs is in [`architecture.md`](architecture.md#simulation-and-host).

## Hiding, fading and flashing

`Entity.Visible`, `Entity.Tint`, `Entity.Flash` and `Entity.Unlit` reach everything beneath the entity.
`Renderer.Visible` and a renderer's own `Color` reach one renderer. None of them stops the entity
stepping:

```csharp
Visible = _shown;
Tint = ColorRgba.White with { A = (byte)(255f * (1f - _fade.Value)) };
Flash = _selected ? 0.5f : 0f;
```

A document may author the tint instead, as `tint` on an entry in the `ColorRgba` form. A tile map's tiles never
overlap. Its tint's alpha fades the whole map evenly.

## Two layers, and draw order

A frame carries two ordered lists. The world layer is placed by the camera and culled against it. The
screen layer is in canvas pixels, culled against `Run.Canvas`, and draws over the world layer. A tree
whose root is a `ScreenEntity` is on the screen layer ([`ui.md`](ui.md)), and any other tree is in the
world, with any `ScreenEntity` beneath its plain root.

Within a layer, what draws later has the higher sum of the entity's `ZIndex` up its ancestry and the
renderer's own `ZIndex`. Ties break by file order in a document and then by attachment order. A top-down
scene sets `Scene.YSort` to order world renderers in one band by their root entity's Y.

A child that must keep one band whatever its parent's sets `ZIndexIsAbsolute`. The sum stops there, and
the child's own descendants sum from it:

```csharp
Entity glow = new(lantern) { ZIndex = 40, ZIndexIsAbsolute = true };
```

A screen root that sets `SortsWithWorld` leaves the screen layer and draws at its band among the
world's renderers, still laid out and clipped in canvas pixels, and the camera never moves it. A panel
the actors walk in front of takes a band between the background's and theirs.

## Parallax

An entity's `ScrollFactor` scales how far it moves with the camera. Zero on both axes pins the entity to
the screen, and one is the world. Draw order is the same `ZIndex` sum whatever the factor:

```csharp
ScrollFactor = new Vector2(0.5f, 1f);
ZIndex = -10;
Add(new SpriteRenderer(Hills) { Tiling = new Vector2(float.PositiveInfinity, 0f) });
```

`ScrollOffset` moves where the root's subtree draws, in world units, after the factor. It is for a root
that cannot move, such as a `TileMap`. Move any other root by its `Position`. A write cuts to the new
place. The entity draws as if by a camera centred at
`ScrollCenter + (Centre - ScrollCenter) * ScrollFactor - ScrollOffset`. `Camera.CanvasToWorld` with a
factor answers before the offset, and the caller subtracts it.

A document may author either instead, as `scrollFactor` and `scrollOffset` on an entry. Both are for a root
on the world layer. Colliders require a factor of one and a zero offset. Screen notifiers follow
the layer's view, which `Camera.GetVisibleRegion` gives in the layer's coordinates.

## Particles

A `ParticleEmitter` spawns from its fixed pool at `Rate` per second, or in a burst from `Emit(count, at)`,
and steps every particle on the fixed tick. `Lifetime`, `Speed` and the other ranges take one value or a
`(min, max)` pair drawn per particle. `Color` and `ScaleOverLifetime` read a `Gradient` and a `Curve` over
each particle's life:

```csharp
Add(new ParticleEmitter(Sprite.White, capacity: 32)
{
    Rate = 20f,
    Lifetime = (0.4f, 0.6f),
    Direction = -Vector2.UnitY,
    Spread = 40f,
    Speed = (30f, 50f),
    Color = Gradient.Linear(ColorRgba.White, ColorRgba.White with { A = 0 }),
});
```

An emitter leaves with its entity, and its particles with it. A burst that outlives what asked for it is an entity of its
own, removed by `RemovesEntityWhenFinished`. A trail that outlives what it follows is the same entity placed as a child. It
rides along, and `RateOverDistance` counts the distance. Before its parent is removed, detach it and turn it off:

```csharp
_trail.Parent = null;
_trailEmitter.Emitting = false;
Scene.Remove(this);
```

An emitter built from a sheet's clip plays it on every particle, each frame for its authored steps, and a
clip that does not loop ends its particle. `FrameMode` stretches the clip over each particle's life instead,
or picks one frame at spawn. An emitter built from loose pictures picks one at random for each
particle by default, and `FrameMode.InOrderAtSpawn` deals them in turn instead:

```csharp
Add(new ParticleEmitter([shardLarge, shardSmall, shardSmall], capacity: 12) { Speed = (40f, 90f), Spread = 360f });
```

`FlipX` mirrors each new particle as a negative X scale on the entity would,
and a particle keeps that mirror for its life:

```csharp
_puff = new ParticleEmitter(CapsuleAssets.Sprites.PuffSheet.Clips.Puff, capacity: 4) { Direction = -Vector2.UnitX, Speed = 12f };
...
_puff.FlipX = facingLeft;
_puff.Emit(1);
```

`Noise` swirls particles through a flow field, `Collision` bounces them off or ends them on what a
`CollisionMask` names, and `EmitOnDeath` bursts a second emitter where each one dies. A `ParticleDeath` keeps the
burst to one cause, here a drop that lands and not one whose life runs out in the air:

```csharp
ParticleEmitter spray = new(Sprite.White, capacity: 48) { Noise = new ParticleNoise(strength: 18f, size: 24f) };
Add(new ParticleEmitter(Sprite.White, capacity: 32)
{
    Rate = 20f,
    Gravity = new Vector2(0f, 400f),
    Collision = ParticleCollision.Kill(new CollisionMask("solid")),
    EmitOnDeath = new SubEmission(spray, count: 3, ParticleDeath.Collision),
});
Add(spray);
```

## Lighting

A scene lowers the light with `Scene.Ambient`. A `PointLight` or `PolygonLight` adds to the light where it
reaches, and every world sprite, polygon, line, tile and glyph is drawn at its colour times the light at its pixel.
The light starts at the ambient, and a light of 1 over white ambient doubles what it covers, with no ceiling past
that. In a `Scene.Unlit` scene nothing is multiplied, and the ambient is only what `SampleLight` reads where no
light reaches. A light follows its entity's position, rotation and scale on each axis, and a negative scale mirrors it.
A `ParticleEmitter` whose `Light` is set adds one light for each live particle, placed, turned and scaled as the
particle and coloured by its `Color`, whose alpha fades the light. `new ParticleEmitter(capacity)` draws those lights and no sprite.
A light's own sprite adds its colour times its alpha. A custom falloff goes in the alpha of a white image or the
grey of an opaque one, never both, which would square it.

Only a light lights. A `BlendMode.Additive` draw lights nothing and is lit like any other draw. A glow that should
stay bright in a dim room sets `Entity.Unlit`, which keeps everything beneath the entity at its own colour, or a
document sets `unlit` on its entry. `Scene.Unlit`, or `unlit` at a document's root, draws the scene as if it were
the unlit root of every entity, its clear colour included. The screen layer is never lit, but a `ScreenEntity` that
sorts with the world is lit with it. A scene with white ambient and no light runs no light pass. A shader can read the light itself with
`SampleLight` ([`shaders.md`](shaders.md)). A `Renderer` adds a light of its own with `FrameView.Add(in LightIntent)`
or `FrameView.AddLight(in PolygonIntent, float)`.

A lit sprite reads the light once for every pixel it shades, and a light costs the pixels it covers. Art stacked
deep over the same pixels pays the read at every layer.

## Text

A `Label` draws text from a bitmap font baked to texture pages. A run is laid out left to right, one
glyph per codepoint, with the kerning the font declares. There is no shaping, no bidirectional layout and
no distance field. `FirstLine` and `MaxLines` page a long text through a fixed box, and `Exclusions` flows
its lines around any number of `Shape2D` shapes, such as a portrait in the box's corner. `Case` draws a run
in capitals or small letters by the rules of the run's language, and `Text` stays as written.

`BitmapFont.Default` ships inside the runtime and needs no asset. Other fonts are authored under `Assets/`
([`assets.md`](assets.md#fonts)). `GlyphRun` is the layout every placement comes from, for code that
emits its own per-glyph sprites. A label given a text key shows it in the run's language
([`localization.md`](localization.md)).

## Visibility

A `VisibleOnScreenNotifier2D` reports when a rect on its entity meets the camera's `VisibleRegion`. Its
rect follows scale up the ancestry as a `BoxCollider2D` does. An entity with a scale of `(-1, 1)` mirrors
its sprite, its box and its notifier together.

Set `PauseWhenOffScreen` on the notifier to step the entity only near the view. Give the rect a
`Margin` to wake it before it shows. Children with their own step mode keep following that mode.
