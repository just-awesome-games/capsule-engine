namespace Capsule.Physics;

// Where a step stands against its contact settle. A collider moved once contacts have gathered shows in them
// only on the next step.
internal enum ContactPhase
{
    // Outside a step, during the entity steps, and while joining entities place their colliders.
    Unsettled,

    // Contacts have gathered and their handlers run.
    Dispatching,

    // The late steps, which read the settled contacts.
    Settled,
}
