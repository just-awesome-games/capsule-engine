namespace Capsule.Bench;

// The asset corpus's projects, wired as docs/build-and-publish.md wires a game building from an engine
// clone: a logic project holding Assets/, and a build project running CapsuleBuild with a toy importer.
// The corpus has no shell, since building the logic project is what runs the asset build.
internal static class AssetCorpusProjects
{
    // The engine repository's own Directory.Build.props and .targets are for the engine's projects.
    // These shadow them, as a game outside the repository would have its own.
    private const string DirectoryBuildProps = """
        <Project>
          <Import Project="$(MSBuildThisFileDirectory)Directory.Build.local.props" Condition="Exists('$(MSBuildThisFileDirectory)Directory.Build.local.props')" />

          <PropertyGroup>
            <TargetFramework>net10.0</TargetFramework>
            <Nullable>enable</Nullable>
            <ImplicitUsings>enable</ImplicitUsings>
          </PropertyGroup>
        </Project>

        """;

    private const string DirectoryBuildTargets = """
        <Project>
        </Project>

        """;

    private const string LogicProject = """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <CapsuleGameLogic>true</CapsuleGameLogic>
          </PropertyGroup>

          <!-- Source mode replaces the package with the clone's project before restore. -->
          <ItemGroup>
            <PackageReference Include="JAG.Capsule" Version="[0.0.0]" />
            <ProjectReference Include="../AssetCorpus.Build/AssetCorpus.Build.csproj" OutputItemType="CapsuleBuildTool" ReferenceOutputAssembly="false" />
          </ItemGroup>
        </Project>

        """;

    private const string BuildProject = """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <OutputType>Exe</OutputType>
          </PropertyGroup>

          <ItemGroup>
            <PackageReference Include="JAG.Capsule.Build" Version="[0.0.0]" />
          </ItemGroup>
        </Project>

        """;

    private const string BuildProgram = """
        using AssetCorpus.Build;
        using Capsule.Build;

        return CapsuleBuild.Configure(args)
            .AddImporter(new RoomImporter())
            .Run();

        """;

    // A palette imports as a tile set, and a room as a scene of one tile map that paints from its palette's set.
    private const string RoomImporter = """
        using System.Text;
        using Capsule.Build;

        namespace AssetCorpus.Build;

        // A toy editor format. A palette names its texture, then a tile a line. A room names the palette it draws with
        // and its size, then holds its grid, a row per line of numbers separated by spaces.
        public sealed class RoomImporter : IAssetImporter
        {
            public IReadOnlyList<string> Extensions { get; } = [".palette", ".room"];

            public void Import(AssetImportContext context)
            {
                string[] lines = context.ReadAllText(context.SourcePath).Split('\n', StringSplitOptions.RemoveEmptyEntries);
                if (context.AssetPath.EndsWith(".palette", StringComparison.OrdinalIgnoreCase))
                {
                    ImportPalette(context, lines);
                }
                else
                {
                    ImportRoom(context, lines);
                }
            }

            private static void ImportPalette(AssetImportContext context, string[] lines)
            {
                IEnumerable<string> tiles = lines.Skip(2).Select(static line => line.Split(' ')).Select(static fields =>
                    $"    \"{fields[0]}\": {{ \"cell\": {fields[1]}{(fields.Length > 2 ? $", \"layer\": \"{fields[2]}\"" : string.Empty)} }}");
                context.Write(
                    Path.ChangeExtension(context.AssetPath, ".tileset.json"),
                    $"{{\n  \"texture\": \"{lines[0]["texture ".Length..]}\",\n  \"tileSize\": 16,\n  \"columns\": {lines[1]["columns ".Length..]},\n  \"tiles\": {{\n{string.Join(",\n", tiles)}\n  }}\n}}\n");
            }

            private static void ImportRoom(AssetImportContext context, string[] lines)
            {
                string[] size = lines[1].Split(' ');
                string[][] rows = [.. lines.Skip(2).Select(static row => row.Split(' '))];
                StringBuilder map = new();
                map.Append($"{{\n  \"tileSet\": \"{Path.ChangeExtension(lines[0]["palette ".Length..], ".tileset.json")}\",\n  \"width\": {size[1]},\n  \"height\": {size[2]},\n  \"blocks\": {{");
                for (int top = 0; top < rows.Length; top += 16)
                {
                    for (int left = 0; left < rows[top].Length; left += 16)
                    {
                        IEnumerable<string> block = rows.Skip(top).Take(16).Select(row =>
                            $"      \"{string.Join(' ', row.Skip(left).Take(16).Select(static tile => tile == "0" ? "." : $"t{tile}"))}\"");
                        map.Append($"{(top + left == 0 ? string.Empty : ",")}\n    \"{left},{top}\": [\n{string.Join(",\n", block)}\n    ]");
                    }
                }

                string tiles = Path.ChangeExtension(context.AssetPath, ".tilemap.json");
                context.Write(tiles, map.Append("\n  }\n}\n").ToString());
                context.Write(Path.ChangeExtension(context.AssetPath, ".scene.json"), $"{{ \"entities\": [{{ \"type\": \"tile-map\", \"tiles\": \"{tiles}\" }}] }}\n");
            }
        }

        """;

    // Everything but Assets/, with the engine clone named relative to the corpus root.
    internal static void Write(string root, string engineClone)
    {
        Write(root, "Directory.Build.props", DirectoryBuildProps);
        Write(root, "Directory.Build.targets", DirectoryBuildTargets);
        Write(root, "Directory.Build.local.props", $"""
            <Project>
              <PropertyGroup>
                <CapsuleSourcePath>{engineClone}</CapsuleSourcePath>
              </PropertyGroup>
              <Import Project="$(CapsuleSourcePath)/build/Capsule.Build.props" Condition="'$(CapsuleSourcePath)' != ''" />
            </Project>

            """);
        Write(root, "src/AssetCorpus.Game/AssetCorpus.Game.csproj", LogicProject);
        Write(root, "src/AssetCorpus.Build/AssetCorpus.Build.csproj", BuildProject);
        Write(root, "src/AssetCorpus.Build/Program.cs", BuildProgram);
        Write(root, "src/AssetCorpus.Build/RoomImporter.cs", RoomImporter);
    }

    private static void Write(string root, string relativePath, string text)
    {
        string path = Path.Combine(root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text.ReplaceLineEndings("\n"));
    }
}
