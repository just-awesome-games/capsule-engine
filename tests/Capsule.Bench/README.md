# Capsule.Bench

The engine's performance harness, run by hand and never by CI or the commit hook. It is a Capsule game laid out as [`docs/build-and-publish.md`](../../docs/build-and-publish.md) describes, and each top-level scene is a workload. A scene declares its lane with `[Workload(...)]`, and the suite refuses one without it. A scene that declares several lanes is measured once in each. A lane's row is named for its class unless `Row` names a variant, which the class builds on its own document when `Workloads.Running` holds that name. `--scene` takes a row's name. A nested scene is part of the workload that declares it.

- `WorkloadKind.Simulation` runs headless with no window, device or media. It times 600 fixed steps after 180 warm-up steps. Between steps the driver builds the frame a presenting host would and times it apart.
- `WorkloadKind.Rendering` runs windowed for six real seconds on the attribute's surface: `Surface.Canvas360` (640x360 pixel-perfect, the default) or `Surface.Hd1080` (1920x1080, not pixel-perfect). Every texture takes the nearest texel, from `Assets/.config.json`, except the `hd-*` textures and those under `Painted/`, which filter linearly. `Painted/` ships compressed as BC7. It drops the first 120 frames or the first second, whichever is longer, and measures each frame's update, build and submission, its interval, and the bytes it allocates.
- `WorkloadKind.Paced` runs headless through the host's frame loop for six real seconds, paced to the step rate as a window presenting once a step would be. Each frame runs the steps its wall time bought, within the step bound and the step budget. A step that overruns its length shows in the frame interval a player would see. It drops the first second and measures frame interval, steps run, each frame's update and build, and the bytes it allocates.
- `Mix64` is not a scene. The suite runs it inside the suite's process, alongside the headless lane, and it times the host's sound mix one 512-frame block at a time with no device: 63 resident voices resampled at spread pitches and one stream.

A record worth keeping comes from the bench published NativeAOT with its development plane kept, compiled as a shipped game is. A JIT-compiled run cannot see a setting that changes only native code, such as `OptimizationPreference`. Publish and run from the repository root:

```text
dotnet publish tests/Capsule.Bench -c Release -r win-x64 --self-contained true -p:PublishAot=true -p:CapsuleShipping=false -o artifacts/bench/publish
artifacts/bench/publish/Capsule.Bench suite --label <text> [--lane simulation|rendering|paced] [--uncapped] [--row <name>]...
```

`dotnet run -c Release --project tests/Capsule.Bench --` takes every command below JIT-compiled with `TieredCompilation=false`, for iterating and profiling. Its absolute numbers differ from the publish's.

`--scale <n>` on a workload run by hand multiplies the populations of the workloads that read `Workloads.Scaled`, 1 when absent. The same row at 1, 4 and 16 is its scaling curve, and a row whose cost grows faster than its scale has found something. The suite takes no scale, and a record always holds scale 1.

`--lane` runs one lane, and the record's `lane` names it (`all` without the option). The windowed lane paces to vertical sync unless `--uncapped` is given, and then `intervalMs` is the host's true frame cost. The suite refuses `--uncapped` with a headless lane. Each `--row` keeps the record to the rows it names, and `Mix64` runs only in a record that names none. Each workload runs in a child process on the engine's own command line, and `-- --scene Crowd1k [--uncapped]` runs one by hand. A record goes to `artifacts/bench/records/<UTC timestamp>.json`, a frame CSV to `artifacts/bench/<row>.csv`, and the captures of `Still`'s rows to `artifacts/bench/<row>-<label>.png`. Git ignores all three.

`results/` holds the last full record of each lane, and Git's history holds the ones before it. A change that moves a lane's numbers copies its own record over `results/<lane>.json`. A capture a later change is measured against is kept under `results/captures/<label>/`.

## Reading a record

A record is a header (`timestamp`, `label`, `lane`, `uncapped`, `commit`, `configuration`, `nativeAot`, `os`, `cpu`, `gpu`, `engineVersion`) and one row per workload. A row has `name`, `mode`, `surface`, `gen0Collections` over the measured window, and its lane's columns. The other lanes' columns are null.

- Headless: `steps`, `stepMs` {median, p95} for the fixed step alone, `viewMs` {median, p95} for building the frame after it, and `stepBytes` and `viewBytes`, the exact bytes the measured steps and builds allocated on their thread. A row that allocates by design says so in its workload's summary. Every other row reads 0.
- Windowed: `frames`, `drawMs` {median, p95, max} for `FrameRenderer.Draw` alone, `recordedDrawMs` {median, p95, max} for it over the frames that ran a step, which record a new build where the rest draw the last one again, `updateMs` {median, p95, max} for the frame's input, steps and host upkeep, `viewMs` {median, p95} for the frame's build over the frames that ran a step, `frameBytes`, the bytes the frame thread allocated over the measured frames, `uploadBytes`, the bytes of sprite instances they uploaded to the device, `textureBytes`, the most device memory every texture held at the end of a measured frame's recording, render targets included, and `intervalMs` {median, p95, max} from frame start to frame start. `captureSha256` appears on the rows of `Still` (`Still`, `StillLit`, `StillShaded` and `StillHd`). It hashes the capture's decoded pixels and changes only when the renderer's output did.
- Paced: `frames`, `steps` for the fixed steps those frames ran, one a frame while the workload keeps pace, `updateMs` {median, p95, max}, `viewMs` {median, p95} for the frame's build over the frames that ran a step, `frameBytes`, and `intervalMs` {median, p95, max} from frame start to frame start.
- Mixer: `steps` for the blocks mixed, `stepMs` {median, p95} for one block, and `stepBytes`, the bytes the measured blocks allocated.

Changing a workload's definition resets its history. Compare by label and commit. Compare an uncapped record only with another uncapped record. Under Direct3D 12 at the default one frame in flight, an uncapped frame's GPU work waits for its CPU work, and the interval is their sum. A light workload's uncapped interval moves with the machine's state between sessions. A change is measured against a build of the committed tree run back to back with it. An older record lacks the columns added after it, and these measured differently:

- Headless rows before `perf-lazy-view`: `stepMs` includes the frame build.
- Paced rows before `frame-columns`: `viewMs` covers every frame.
- Records before `h11` ran JIT-compiled.
- Windowed rows before `h13` drop only their first 120 frames, which an uncapped run passes within its first 40 ms.
- `captureSha256` before `natives-6` hashes the PNG file.

To add a workload, add a scene class with a `[Workload]` attribute under `Capsule.Bench.Logic/Scenes/`, composed from `Entities/`, `Components/`, `Cameras/` and `UI/` as a game would be. A level an editor would export is a `*.scene.json` under `Assets/Scenes/`, as `Stage` claims `stage.scene.json`. Commit a large generated grid as data, one row per line. Frame a workload with `ParkedCamera` unless camera travel is the point, and keep anything captured static.

## Profiling a workload

The `Soak` driver runs a headless workload for 20 real seconds after 180 warm-up steps, or for `--soak-seconds <n>`. It prints the steps and their mean, `threadBytes` and `processBytes` allocated, the collections per generation, and the managed heap as `heapStart`, `heapEnd` and `heapMax`. A heap that grows shows as `heapEnd` and `heapMax` above `heapStart`. `SoakView` also builds the frame between steps.

```text
dotnet build -c Release tests/Capsule.Bench
mkdir -p artifacts/bench/traces
dotnet-trace collect --profile dotnet-sampled-thread-time -o artifacts/bench/traces/Crowd1k.nettrace --show-child-io -- <full path to tests/Capsule.Bench/bin/Release/net10.0/Capsule.Bench.exe> --scene Crowd1k --headless --driver Soak
dotnet-trace report artifacts/bench/traces/Crowd1k.nettrace topN -n 30 [--inclusive]
```

`dotnet-trace` creates no directory and needs the shell's absolute path. `topN` ranks by exclusive time, and `--inclusive` by time with the method anywhere on the stack. A small inlined method shows up as its caller's time. The sampler's own pauses show up as `Thread.PollGC` time and count toward every method above it on the stack, such as a long `Array.Copy` of references. A method whose inclusive time is mostly `PollGC` needs a before-and-after `StepTimer` run before it counts as a cost. To find what allocates, collect with `--profile gc-verbose` and read the `GC/AllocationTick` stacks in PerfView. `--format Speedscope` writes a flame graph for speedscope.app. Traces stay under `artifacts/bench/`.

The `Startup` driver times a load. It prints `bootMs`, from the start of the process to the first step's request, the bytes allocated by then, each of the first eight steps, and the managed heap held after them, then ends the run. `bootMs` holds the runtime's own start, and a workload is read against a lighter one from the same build:

```text
artifacts/bench/publish/Capsule.Bench --scene StartSpawns --headless --driver Startup [--scale <n>]
```

`LevelPrefetch` and its rows time a scene boundary paced, as a player sees it. The `LevelSwap` driver prints the collections of each generation and the collection pause time from the prefetch step to three steps after the boundary, and the frame CSV holds each frame's `updateMs`:

```text
artifacts/bench/publish/Capsule.Bench --scene LevelPrefetchHuge --headless --driver LevelSwap --frames artifacts/bench/level-swap.csv --exit-after 4
```

## Allocation in a NativeAOT build

The allocation tests and `dotnet run` run JIT-compiled code, and a shipped game runs NativeAOT code. A call that allocates nothing under the JIT can allocate after NativeAOT compilation, and nothing on the JIT side reports it. `Marshal.SizeOf<T>()` allocates 32 bytes a call under NativeAOT and none under the JIT, for any `T`. The other way round, a JIT-compiled run allocates 32 bytes on the frame that first calls each SDL function, as the runtime binds it, and a NativeAOT run does not. A function first called late, such as the staging buffer's release once a load settles, puts those bytes in a measured frame. Measure a published build before a release and after any upgrade of .NET or SDL. Publish the game with the development flags kept, then drive it windowed and headless:

```text
dotnet publish src/MyGame.Shell -c Release -r win-x64 --self-contained true -p:PublishAot=true -p:CapsuleShipping=false -o artifacts/bench/aot
artifacts/bench/aot/MyGame.exe --driver <Name> --frames artifacts/bench/aot-window.csv --exit-after 60
artifacts/bench/aot/MyGame.exe --driver <Name> --headless --frames artifacts/bench/aot-headless.csv --exit-after 30
```

The frame CSV's `bytes` column is what the frame thread allocated from that frame's start to the next one's, and `processBytes` what every thread did. A steady allocation in the windowed run that the headless run lacks comes from presentation or media: the renderer, the window or the audio device. One in both can come from the steps, the frame build, the driver or the host's upkeep, and needs those split apart.

## Input latency

```text
dotnet run -c Release --project tests/Capsule.Bench -- latency [--label <text>] [--cap <hz>] [--low-latency]
```

`latency` plays `Still` windowed for 25 seconds under vertical sync, or with no vertical sync at the frame cap `--cap` names. Compare its records by label.

- Presses: after two seconds of warm-up, a thread in the run presses and releases F13 for 20 seconds, at random gaps of 30 to 110 ms and holds of 10 to 45 ms. On Windows each press is a scancode `SendInput`, which reaches SDL through the OS queue as a player's does and is sent only while the window is in front. Leave it in front for the run. Elsewhere the press is an SDL event pushed straight into SDL's queue.
- Measure: each press runs from its event's SDL timestamp to the return of the present of the first frame whose steps consumed it.
- Record: `artifacts/bench/records/latency/<UTC timestamp>.json` holds the suite's header less `lane` and `uncapped`, then `workload`, `vsync`, `cap`, `injection` (`SendInput` or `SDL_PushEvent`), `injected` and `presses` counts, `latencyMs` {median, p95, max}, and `injectedLatencyMs`, the same span from the injector's own clock, paired press for press and null when a press went unmeasured. Windows stamps an event with its message time, in whole ticks of a coarse clock, which puts `latencyMs` above `injectedLatencyMs`.

A present's return is not the frame reaching the display, and `latency` cannot see the frames the swapchain queues after it. On Windows, Intel's PresentMon measures that span from outside the process, and needs no elevation for a run started after it. Start it in one terminal, then the run in another while it waits out its delay:

```text
presentmon --process_name Capsule.Bench.exe --output_file artifacts/bench/presentmon.csv --timed 20 --delay 3 --no_console_stats --v2_metrics --terminate_after_timed
tests/Capsule.Bench/bin/Release/net10.0/Capsule.Bench.exe --scene Still --frames artifacts/bench/latency/frames.csv --exit-after 25 --latency artifacts/bench/latency
```

`DisplayLatency` runs from the return of the previous present to the frame on screen, and a press is sampled about one host wait into it. `DisplayLatency` less `FrameTime` is a present's return to the frame on screen, and `injectedLatencyMs` plus that is a press to the frame on screen. Compare `--low-latency` with the default that way, since `Display.LowLatency` moves only the second half. Whether the desktop compositor takes the window varies between runs of one build and costs about a refresh. Compare runs with the same `PresentMode`, two of each side. `--process_name` matches every instance. Group its rows by `ProcessID`. A driver's frame-rate target can hold an uncapped run at its own interval. Read the `intervalMs` median first, and the cost from `drawMs` and the GPU engine counter. `SDL_GPU_DRIVER` set to `direct3d12` or `vulkan` measures one driver.

## Asset build

```text
dotnet run -c Release --project tests/Capsule.Bench -- assets [--label <text>] [--runs N]
```

`assets` times the asset build over a fixed-seed game it generates under `artifacts/bench/asset-corpus/`. It regenerates the corpus when `AssetCorpus.Version` changes. The corpus builds from this clone in source mode and holds eight atlases of 600 sprites, 400 sheets, 4,000 unpacked textures, 300 `r8` masks, 400 scene documents of a few hundred KB each, 400 sources of a toy `.room` importer over ten `.palette` files, 1,000 short `.wav` effects, the sample's `.ogg` tracks, six shaders and two fonts.

Each case times `dotnet build --no-restore` of the logic project after one untimed warm-up build. `cold` deletes `obj/.../capsule/` first. Then come `no-change`, one edit each of an unpacked texture, a packed sprite, an `r8` mask, a scene, a `.room` source, a `.palette` and a shader, and `touch-only`, which moves the write time of about 100 files. A row is the case's median over `--runs` (default 3, `cold` once): `case`, `wallMs` for the whole build, `toolMs` for the `CapsuleRunBuildTool` target, and `runs`. A record goes to `artifacts/bench/records/assets/<UTC timestamp>.json` with the suite's header less `uncapped`, plus `corpusVersion`, `corpusFiles` and `corpusBytes`.
