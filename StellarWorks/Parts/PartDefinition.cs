using System.Numerics;
using Newtonsoft.Json;
using StellarWorks.API;
using StellarWorks.Assets;
using StellarWorks.Content;
using StellarWorks.Resources;

namespace StellarWorks.Parts
{
    public enum PlacementSurface { Floor, Wall, Any, Jigsaw }

    public enum SocketKind { Structural, Power, Fluid, Signal }

    public sealed record BoxColliderDefinition(Vector3 Size, Vector3 Center, string? Node = null);

    public sealed record SocketDefinition
    {
        public SocketDefinition(string id, SocketKind kind, Vector3 position, byte? slot = null, Quaternion? rotation = null)
        {
            Id = id;
            Kind = kind;
            Position = position;
            Slot = slot;
            Rotation = rotation ?? Quaternion.Identity;
        }

        public string Id { get; }
        public SocketKind Kind { get; }
        public Vector3 Position { get; }
        public byte? Slot { get; }
        public Quaternion Rotation { get; internal init; }
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string? Label { get; init; }
        public uint? TintRgb { get; init; }
        public bool CreateFluidBufferOnContact { get; init; } = true;
    }

    public sealed record JigsawEndpointDefinition
    {
        public JigsawEndpointDefinition(ContentId id, Vector3 position, Quaternion? rotation = null)
        {
            Id = id;
            Position = position;
            Rotation = rotation ?? Quaternion.Identity;
        }

        public ContentId Id { get; }
        public Vector3 Position { get; }
        public Quaternion Rotation { get; internal init; }
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public float? ForcedRollDegrees { get; init; }
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public bool ExtendChainOnAim { get; init; }
    }

    public sealed record SocketRelay(string First, string Second);

    public sealed record ItemCost(ContentId Item, int Quantity);

    public sealed class PartDefinition : IContentDefinition
    {
        internal PartDefinition(PartBuilder builder, IReadOnlyList<ComponentSpec> components)
        {
            Id = builder.Id;
            Name = builder.Name;
            Description = builder.Description;
            NameKey = builder.NameKey;
            DescriptionKey = builder.DescriptionKey;
            Model = builder.Model;
            NativeModelPartId = builder.NativeModelPartId;
            Icon = builder.Icon;
            Size = builder.Size;
            Mass = builder.Mass;
            Resistance = builder.Resistance;
            Category = builder.Category;
            Surface = builder.Surface;
            Mount = builder.Mount;
            Colliders = Array.AsReadOnly(builder.Colliders.ToArray());
            Sockets = Array.AsReadOnly(builder.Sockets.Select(socket =>
                socket with { Rotation = Quaternion.Normalize(socket.Rotation) }).ToArray());
            SocketRelays = Array.AsReadOnly(builder.SocketRelays.ToArray());
            JigsawPoints = FreezeEndpoints(builder.JigsawPoints, asPoints: true);
            JigsawNodes = FreezeEndpoints(builder.JigsawNodes, asPoints: false);
            HasNativeStorage = builder.HasNativeStorage;
            Costs = Array.AsReadOnly(builder.Costs.ToArray());
            Research = Array.AsReadOnly(builder.Research.ToArray());
            Components = components;
            Metadata = builder.Metadata;
        }

        private static IReadOnlyList<JigsawEndpointDefinition> FreezeEndpoints(IEnumerable<JigsawEndpointDefinition> endpoints, bool asPoints) =>
            Array.AsReadOnly(endpoints.Select(endpoint => endpoint with
            {
                Rotation = Quaternion.Normalize(endpoint.Rotation),
                ForcedRollDegrees = asPoints && endpoint.ForcedRollDegrees is { } roll ? MathF.IEEERemainder(roll, 360f) : null,
                ExtendChainOnAim = asPoints && endpoint.ExtendChainOnAim
            }).ToArray());

        public ContentId Id { get; }
        public string Name { get; }
        public string Description { get; }
        public string? NameKey { get; }
        public string? DescriptionKey { get; }
        /// <summary>The glTF asset for a file-backed part.</summary>
        public AssetReference? Model { get; }
        /// <summary>The stock part ID supplying the visual and collision bounds, when present.</summary>
        public ushort? NativeModelPartId { get; }
        public AssetReference? Icon { get; }
        public Vector3 Size { get; }
        public float Mass { get; }
        public float? Resistance { get; }
        public ContentId Category { get; }
        public PlacementSurface Surface { get; }
        public string? Mount { get; }
        public IReadOnlyList<BoxColliderDefinition> Colliders { get; }
        public IReadOnlyList<SocketDefinition> Sockets { get; }
        public IReadOnlyList<SocketRelay> SocketRelays { get; }
        public IReadOnlyList<JigsawEndpointDefinition> JigsawPoints { get; }
        public IReadOnlyList<JigsawEndpointDefinition> JigsawNodes { get; }
        public bool HasNativeStorage { get; }
        public IReadOnlyList<ItemCost> Costs { get; }
        public IReadOnlyList<ContentId> Research { get; }
        public IReadOnlyList<ComponentSpec> Components { get; }
        internal IReadOnlyDictionary<string, PortDirection> ResourcePorts { get; init; } = null!;
        public ComponentConfiguration Metadata { get; }
    }
}
