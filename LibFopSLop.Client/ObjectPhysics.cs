namespace LibFopSLop.Client
{
    public enum ObjectPhysicsShapeType : byte
    {
        Primitive = 0,
        None = 1,
        ConvexHull = 2,
    }

    /// <summary>Density uses the unchanged viewer Physics Density field units. Missing material fields remain unknown.</summary>
    public sealed record ObjectPhysicsSnapshot(Guid ObjectId, ObjectPhysicsShapeType ShapeType, float? Density, float? Friction, float? Restitution, float? GravityMultiplier);

    public sealed record ObjectPhysicsChange(ObjectPhysicsShapeType? ShapeType = null, float? Density = null, float? Friction = null, float? Restitution = null, float? GravityMultiplier = null);

    public sealed record ObjectPhysicsPropertiesChangedEvent(ObjectPhysicsSnapshot Physics) : ClientEvent;
}
