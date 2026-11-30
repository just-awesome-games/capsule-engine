namespace Capsule.Scenes;

// An entity held in an array of this struct, which spares each store the array's element type check.
internal readonly record struct EntityEntry(Entity Entity);
