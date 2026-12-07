using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;

namespace Capsule.Generators;

// The methods an applier reads a member's JSON object through: one Fill per class, setting its members, and one
// Object per member type, which picks the instance to fill. CapsuleEntities and CapsuleScenes each declare those
// their own members reach.
internal static class ObjectRenderer
{
    private const string Members = "global::Capsule.Scenes.AuthoredMembers";

    // A Fill method's statements sit one level inside its braces.
    private const string StatementIndent = "            ";

    /// <summary>
    /// Every class the models reach, once, with the keys of the subclasses each can construct. Two subclasses of one
    /// class claiming one key are refused once, naming both, though every class they share claims for both, and the
    /// first by declaration keeps it.
    /// </summary>
    internal static EquatableArray<KeyedObject> Keyed(IEnumerable<ObjectModel> reached, string rootNamespace, List<Diagnostic> diagnostics)
    {
        Dictionary<string, ObjectModel> objects = new(StringComparer.Ordinal);
        foreach (ObjectModel model in reached)
        {
            objects[model.QualifiedName] = model;
        }

        List<KeyedObject> keyed = [];
        HashSet<string> reported = new(StringComparer.Ordinal);
        foreach (ObjectModel model in objects.Values.OrderBy(static model => model.QualifiedName, StringComparer.Ordinal))
        {
            List<Diagnostic> found = [];
            Dictionary<string, ObjectModel> claimed = RegistryPass.Keyed(
                found,
                model.Subclasses.Items.Select(name => objects[name]).Where(static subclass => subclass.Construction != ObjectConstruction.None),
                rootNamespace);
            diagnostics.AddRange(found.Where(diagnostic => reported.Add(diagnostic.Id + diagnostic.Location + diagnostic.GetMessage(CultureInfo.InvariantCulture))));

            keyed.Add(new KeyedObject(model, new([.. claimed.OrderBy(static entry => entry.Key, StringComparer.Ordinal).Select(static entry => (entry.Key, entry.Value.QualifiedName))])));
        }

        return new([.. keyed]);
    }

    /// <summary>Every authored member the objects declare, which the generated class sets through its accessors and lookups.</summary>
    internal static IEnumerable<PropertyModel> Authored(EquatableArray<KeyedObject> objects) =>
        objects.Items.SelectMany(static entry => entry.Model.Authored);

    /// <summary>
    /// Refuses each entity reference a shared object would read, which names an entry of one scene, and each member
    /// code can set once the object is built, which every scene composed from the document would see change. The
    /// class a <c>ReadOnlyMemory</c> member holds, every subclass a type key can name and every object either holds
    /// are all read once per document.
    /// </summary>
    /// <param name="members">The members the generated class reads directly.</param>
    internal static void RefuseSceneReadsInShared(IEnumerable<PropertyModel> members, EquatableArray<KeyedObject> objects, List<Diagnostic> diagnostics)
    {
        Dictionary<string, ObjectModel> byName = objects.Items.ToDictionary(static entry => entry.Model.QualifiedName, static entry => entry.Model, StringComparer.Ordinal);
        HashSet<DeclaredAt> reported = [];
        foreach (PropertyModel shared in members.Concat(Authored(objects)).Where(static property => property is { Shared: true, Kind: PropertyKind.Object, Settable: true }))
        {
            // An element of an array or a memory is always constructed, as its class or a subclass a type key names.
            // An object a member holds may be any subclass, which the document fills in place.
            HashSet<(string, bool)> walked = [];
            Stack<(string Name, bool Constructed)> reached = new([(shared.Type, true)]);
            while (reached.Count > 0)
            {
                (string name, bool constructed) = reached.Pop();
                if (!walked.Add((name, constructed)) || !byName.TryGetValue(name, out ObjectModel root))
                {
                    continue;
                }

                IEnumerable<PropertyModel> reads = root.Subclasses.Items.Select(subclass => byName[subclass]).Prepend(root)
                    .Where(model => !constructed || model.Construction != ObjectConstruction.None)
                    .SelectMany(static model => model.Authored);
                foreach (PropertyModel read in reads)
                {
                    if (read.Kind == PropertyKind.Object)
                    {
                        reached.Push((read.Type, read.Array));
                    }

                    if (read.Kind == PropertyKind.Reference && reported.Add(read.At))
                    {
                        diagnostics.Add(Diagnostic.Create(
                            Diagnostics.InvalidAuthorableMember,
                            read.At.Location(),
                            $"{read.Declaring.Replace("global::", string.Empty)}.{read.Name}",
                            $"names an entity of one scene, and '{shared.Declaring.Replace("global::", string.Empty)}.{shared.Name}' reads its elements once for every scene composed from a document. Drop [Authorable] and find the entity in code, or declare '{shared.Name}' as an array"));
                    }
                    else if (read is { Mutable: true, Kind: not PropertyKind.Reference } && reported.Add(read.At))
                    {
                        string setter = read.Field ? "Declare it as a property with { get; init; }" : "Declare it { get; init; }";
                        diagnostics.Add(Diagnostic.Create(
                            Diagnostics.InvalidAuthorableMember,
                            read.At.Location(),
                            $"{read.Declaring.Replace("global::", string.Empty)}.{read.Name}",
                            $"can be set once its object is built, and '{shared.Declaring.Replace("global::", string.Empty)}.{shared.Name}' shares that object with every scene composed from a document. {setter}, or declare '{shared.Name}' as an array"));
                    }
                }
            }
        }
    }

    // Game.Movement's builder is Object_Game_Movement.
    internal static string Builder(string qualifiedName) => "Object_" + CodeText.TypeIdentifier(qualifiedName);

    /// <summary>
    /// The builder of each member type the members reach, the Fill of every class, and the constructor accessor of
    /// each class only an accessor constructs.
    /// </summary>
    /// <param name="members">The members the generated class reads directly, whose object types need a builder.</param>
    internal static string Methods(EquatableArray<KeyedObject> objects, IEnumerable<PropertyModel> members)
    {
        Dictionary<string, KeyedObject> byName = objects.Items.ToDictionary(static entry => entry.Model.QualifiedName, StringComparer.Ordinal);
        IEnumerable<string> built = members.Concat(Authored(objects))
            .Where(static property => property.Kind == PropertyKind.Object && property.Settable)
            .Select(static property => property.Type)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(static type => type, StringComparer.Ordinal);

        StringBuilder methods = new();
        foreach (string type in built)
        {
            methods.Append(Build(byName[type], byName));
        }

        foreach (KeyedObject entry in objects.Items)
        {
            methods.Append(Fill(entry.Model, objects));
        }

        foreach (KeyedObject entry in objects.Items.Where(static entry => entry.Model.Construction == ObjectConstruction.Accessor))
        {
            methods.Append(EntityAccessorRenderer.Constructor(entry.Model.QualifiedName, string.Empty));
        }

        return methods.ToString();
    }

    // Picks the instance a member's object fills: the subclass its type key names, or with no type the instance the
    // member holds, as its own class, or a new one of the member's class. A member with no setter replaces nothing.
    // Its type key stays unread, and the document refuses it.
    private static string Build(KeyedObject entry, Dictionary<string, KeyedObject> byName)
    {
        ObjectModel model = entry.Model;
        string name = model.QualifiedName;
        string types = CodeText.Literal(string.Join(", ", entry.Types.Items.Select(static type => type.Key)));
        string fresh = Construct(model) ?? $"throw members.NotAType({types})";
        StringBuilder arms = new();
        if (model.Subclasses.Items.IsEmpty)
        {
            arms.Append($"            null => {Fill(name)}(held ?? {fresh}, members),\n");
        }
        else
        {
            arms.Append("            null => held switch\n            {\n");
            foreach (string subclass in model.Subclasses.Items)
            {
                arms.Append($"                {subclass} subclass => {Fill(subclass)}(subclass, members),\n");
            }

            // A throw expression cannot be an argument. A class nothing constructs throws as the arm itself.
            string unheld = Construct(model) is { } constructed ? $"{Fill(name)}({constructed}, members)" : fresh;
            arms.Append($"                null => {unheld},\n")
                .Append($"                _ => {Fill(name)}(held, members),\n")
                .Append("            },\n");
        }

        foreach ((string key, string type) in entry.Types.Items)
        {
            arms.Append($"            {CodeText.Literal(key)} => {Fill(type)}({Construct(byName[type].Model)}, members),\n");
        }

        return $$"""

                    private static {{name}} {{Builder(name)}}({{name}}? held, {{Members}} members, bool replaces) => (replaces ? members.Type() : null) switch
                    {
            {{arms}}            _ => throw members.NotAType({{types}}),
                    };

            """;
    }

    // A subclass fills what its base's Fill sets through that Fill, then sets its own members.
    private static string Fill(ObjectModel model, EquatableArray<KeyedObject> objects)
    {
        (string? ancestor, IEnumerable<PropertyModel> own) = PropertyReadRenderer.Inherited(
            [.. model.Authored],
            objects.Items
                .Where(entry => entry.Model.Subclasses.Items.Contains(model.QualifiedName, StringComparer.Ordinal))
                .OrderBy(static entry => entry.Model.Subclasses.Items.Length)
                .Select(static entry => (entry.Model.QualifiedName, (IReadOnlyList<PropertyModel>)[.. entry.Model.Authored])));
        string inherited = ancestor is null ? string.Empty : $"{StatementIndent}{Fill(ancestor)}(target, members);\n";

        return $$"""

                    private static {{model.QualifiedName}} {{Fill(model.QualifiedName)}}({{model.QualifiedName}} target, {{Members}} members)
                    {
            {{inherited}}{{PropertyReadRenderer.Assignments(own, "target", model.QualifiedName, StatementIndent)}}{{PropertyReadRenderer.Declares(model.Authored, StatementIndent)}}            return target;
                    }

            """;
    }

    private static string Fill(string qualifiedName) => "Fill_" + CodeText.TypeIdentifier(qualifiedName);

    private static string? Construct(ObjectModel model) => model.Construction switch
    {
        ObjectConstruction.New => $"new {model.QualifiedName}()",
        ObjectConstruction.Accessor => $"{EntityAccessorRenderer.ConstructorName(model.QualifiedName)}()",
        _ => null,
    };
}
