using Capsule.Bench.Logic.Cameras;

namespace Capsule.Bench.Logic.Scenes;

/// <summary>
/// Four painted tile layers of 16-unit tiles under a looping 1920 by 1080 camera, two of them scrolled,
/// some 33 000 cells in view: what a frame pays per visible cell to build and to submit.
/// </summary>
/// <remarks>Row <c>TileLayersEdited</c> parks the camera and repaints one visible cell of the front layer every step.</remarks>
[Workload(WorkloadKind.Simulation)]
[Workload(WorkloadKind.Simulation, Row = Edited)]
[Workload(WorkloadKind.Rendering, Surface.Hd1080)]
public sealed class TileLayers : Scene
{
    private const string Edited = "TileLayersEdited";
    private const int TileSize = 16;
    private const int Wide = 512;
    private const int High = 256;
    private const int Layers = 4;

    private readonly TileMap? _edited;

    public TileLayers()
    {
        Camera = Workloads.Running == Edited
            ? new ParkedCamera(World.HdViewportSize / 2f, World.HdViewportSize)
            : new LoopCamera(World.HdViewportSize / 2f, new Vector2(4_000f, 2_000f)) { ViewportSize = World.HdViewportSize };

        TileSet terrain = new(TileSize, [], CapsuleAssets.Textures.TerrainTexture, 2, 1);
        TileMap? front = null;
        for (int layer = 0; layer < Layers; layer++)
        {
            front = new TileMap(terrain, Wide, High) { ZIndex = layer };
            for (int cell = 0; cell < Wide * High; cell++)
            {
                // One cell in sixteen is left empty, and the rest take either tile and one of four facings.
                int mix = (cell * 31) + (layer * 7) + (cell / Wide * 13);
                if (mix % 16 != 0)
                {
                    front.SetTile(cell % Wide, cell / Wide, mix % 2 == 0 ? "0" : "1", (TileTransform)(mix / 2 % 4));
                }
            }

            if (layer < 2)
            {
                front.ScrollFactor = new Vector2(0.5f + (layer * 0.25f));
            }

            Add(front);
        }

        _edited = Workloads.Running == Edited ? front : null;
    }

    protected override void OnStep(in StepContext context)
    {
        if (_edited is not null)
        {
            (int x, int y) = _edited.CellAt(Camera.Center);
            _edited.SetTile(x, y, context.Tick % 2 == 0 ? "0" : "1");
        }
    }
}
