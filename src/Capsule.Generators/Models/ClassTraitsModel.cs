namespace Capsule.Generators;

/// <summary>One entity or component class and the traits the engine reads from it.</summary>
/// <remarks>Each part of a partial class with a base list makes the same model, and the renderer writes it once.</remarks>
/// <param name="Name">The class's fully qualified name, which orders the file.</param>
/// <param name="Registration">The expression naming the class to the engine, unbound where it is generic.</param>
/// <param name="Traits">The trait bits, as <c>ClassTraitsDescriber</c> defines them.</param>
internal readonly record struct ClassTraitsModel(string Name, string Registration, int Traits);
