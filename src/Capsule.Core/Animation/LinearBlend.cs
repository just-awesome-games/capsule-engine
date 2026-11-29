using System.Numerics;
using Capsule.Rendering;

namespace Capsule.Animation;

// The one linear blend each blendable value type has, shared by linear clips and value tweens. Every member is
// null for a type with no blend. A blend weighs both ends as from * (1 - t) + to * t, which is IEEE-exact on
// every platform and gives an end exactly when the two are equal.
internal static class LinearBlend<T>
{
    internal static readonly Func<T, T, float, T>? Blend;

    internal static readonly Func<T, T, bool>? Same;

    // Refuses a non-finite value, naming the parameter. A colour's channels are bytes and always finite.
    internal static readonly Action<T, string>? RequireFinite;

    // Each delegate is cast through object once, as the type is first used.
    static LinearBlend()
    {
        if (typeof(T) == typeof(float))
        {
            Blend = (Func<T, T, float, T>)(object)(Func<float, float, float, float>)(static (from, to, t) => from == to ? from : (from * (1f - t)) + (to * t));
            Same = (Func<T, T, bool>)(object)(Func<float, float, bool>)(static (a, b) => a == b);
            RequireFinite = (Action<T, string>)(object)(Action<float, string>)(static (value, name) => Guard.Finite(value, name));
        }
        else if (typeof(T) == typeof(Vector2))
        {
            Blend = (Func<T, T, float, T>)(object)(Func<Vector2, Vector2, float, Vector2>)(static (from, to, t) => from == to ? from : (from * (1f - t)) + (to * t));
            Same = (Func<T, T, bool>)(object)(Func<Vector2, Vector2, bool>)(static (a, b) => a == b);
            RequireFinite = (Action<T, string>)(object)(Action<Vector2, string>)(static (value, name) => Guard.Finite(value, name));
        }
        else if (typeof(T) == typeof(Vector4))
        {
            Blend = (Func<T, T, float, T>)(object)(Func<Vector4, Vector4, float, Vector4>)(static (from, to, t) => from == to ? from : (from * (1f - t)) + (to * t));
            Same = (Func<T, T, bool>)(object)(Func<Vector4, Vector4, bool>)(static (a, b) => a == b);
            RequireFinite = (Action<T, string>)(object)(Action<Vector4, string>)(static (value, name) => Guard.Finite(value, name));
        }
        else if (typeof(T) == typeof(ColorRgba))
        {
            Blend = (Func<T, T, float, T>)(object)(Func<ColorRgba, ColorRgba, float, ColorRgba>)ColorRgba.Lerp;
            Same = (Func<T, T, bool>)(object)(Func<ColorRgba, ColorRgba, bool>)(static (a, b) => a == b);
            RequireFinite = static (_, _) => { };
        }
    }
}
