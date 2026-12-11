using System.Numerics;
using Newtonsoft.Json;
using StellarWorks.API;
using StellarWorks.Assets;
using StellarWorks.Content;
using StellarWorks.Resources;

namespace StellarWorks.Parts
{
    /// <summary>Selects the native placement behavior for a part.</summary>
    public enum PlacementSurface
    {
        /// <summary>Snaps the part to a floor surface.</summary>
        Floor,

        /// <summary>Snaps the part to a wall surface.</summary>
        Wall,

        /// <summary>Allows placement against any supported surface orientation.</summary>
        Any,

        /// <summary>Attaches an authored node to a compatible jigsaw point on an existing part.</summary>
        Jigsaw
    }

    /// <summary>Specifies how a part socket connects to other game objects.</summary>
    public enum SocketKind
    {
        /// <summary>A structural attachment or mounting point.</summary>
        Structural,

        /// <summary>A cable connection for a power network.</summary>
        Power,

        /// <summary>A cable connection for a fluid network.</summary>
        Fluid,

        /// <summary>A cable connection for a signal network.</summary>
        Signal
    }

    /// <summary>Describes a box collider in part or model-node coordinates.</summary>
    /// <param name="Size">The positive full dimensions of the box on each axis.</param>
    /// <param name="Center">The center relative to the part or named model node.</param>
    /// <param name="Node">The unique authored glTF node name, or <see langword="null"/> for part coordinates.</param>
    public sealed record BoxColliderDefinition(Vector3 Size, Vector3 Center, string? Node = null);

    /// <summary>Defines a structural or cable socket in the part model's coordinates.</summary>
    public sealed record SocketDefinition
    {
        /// <summary>Creates a socket with a position and orientation.</summary>
        /// <param name="id">A local identifier unique within the part.</param>
        /// <param name="kind">The connection type.</param>
        /// <param name="position">The offset from the part model origin.</param>
        /// <param name="slot">The cable slot. Cable slots start at zero and are contiguous. Structural sockets use <see langword="null"/>.</param>
        /// <param name="rotation">The local orientation. Omit for the identity rotation.</param>
        public SocketDefinition(string id, SocketKind kind, Vector3 position, byte? slot = null, Quaternion? rotation = null)
        {
            Id = id;
            Kind = kind;
            Position = position;
            Slot = slot;
            Rotation = rotation ?? Quaternion.Identity;
        }

        /// <summary>Gets the socket's local ID.</summary>
        public string Id { get; }
        /// <summary>Gets the kind of connection this socket accepts.</summary>
        public SocketKind Kind { get; }
        /// <summary>Gets the socket position relative to the part model origin.</summary>
        public Vector3 Position { get; }
        /// <summary>Gets the cable slot index, or <see langword="null"/> for a structural socket.</summary>
        public byte? Slot { get; }
        /// <summary>Gets the local socket orientation.</summary>
        public Quaternion Rotation { get; internal init; }
        /// <summary>Gets or sets the optional label displayed for the socket.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string? Label { get; init; }
        /// <summary>Gets or sets an optional 24-bit RGB tint for a cable socket.</summary>
        public uint? TintRgb { get; init; }
        /// <summary>Gets or sets whether a fluid connection can create a native buffer at this socket. Defaults to <see langword="true"/>.</summary>
        public bool CreateFluidBufferOnContact { get; init; } = true;
    }

    /// <summary>Defines a position and orientation for matching jigsaw parts.</summary>
    public sealed record JigsawEndpointDefinition
    {
        /// <summary>Creates a jigsaw point or node definition.</summary>
        /// <param name="id">The compatibility ID shared by matching points and nodes.</param>
        /// <param name="position">The offset from the part model origin.</param>
        /// <param name="rotation">The local orientation. Omit for the identity rotation.</param>
        public JigsawEndpointDefinition(ContentId id, Vector3 position, Quaternion? rotation = null)
        {
            Id = id;
            Position = position;
            Rotation = rotation ?? Quaternion.Identity;
        }

        /// <summary>Gets the compatibility ID used to match endpoints.</summary>
        public ContentId Id { get; }
        /// <summary>Gets the position in model-local coordinates.</summary>
        public Vector3 Position { get; }
        /// <summary>Gets the orientation in model-local coordinates.</summary>
        public Quaternion Rotation { get; internal init; }
        /// <summary>Gets or sets the roll angle in degrees imposed when placing a part on this point.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public float? ForcedRollDegrees { get; init; }
        /// <summary>Gets or sets whether aiming at this point can extend an existing chain of parts.</summary>
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public bool ExtendChainOnAim { get; init; }
    }

    /// <summary>Connects a pair of fluid or power sockets on the same part.</summary>
    /// <param name="First">The first declared socket ID.</param>
    /// <param name="Second">A different socket ID of the same kind.</param>
    public sealed record SocketRelay(string First, string Second);

    /// <summary>Specifies a solid item quantity used in a construction cost, recipe or research requirement.</summary>
    /// <param name="Item">The native or registered item ID.</param>
    /// <param name="Quantity">The required quantity, from 1 to 255 when registered in a definition.</param>
    public sealed record ItemCost(ContentId Item, int Quantity);

    /// <summary>Describes a registered part's appearance, placement, requirements and components.</summary>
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

        /// <summary>Gets the registered part ID.</summary>
        public ContentId Id { get; }
        /// <summary>Gets the fallback part name.</summary>
        public string Name { get; }
        /// <summary>Gets the fallback part description.</summary>
        public string Description { get; }
        /// <summary>Gets the localization key for the name.</summary>
        public string? NameKey { get; }
        /// <summary>Gets the localization key for the description.</summary>
        public string? DescriptionKey { get; }
        /// <summary>The glTF asset supplying the part's visuals, when specified.</summary>
        public AssetReference? Model { get; }

        /// <summary>The stock part ID supplying the visual model and collision geometry, when specified.</summary>
        public ushort? NativeModelPartId { get; }
        /// <summary>Gets the optional image used in the build menu.</summary>
        public AssetReference? Icon { get; }
        /// <summary>Gets the part's physical dimensions.</summary>
        public Vector3 Size { get; }
        /// <summary>Gets the part mass in game units.</summary>
        public float Mass { get; }
        /// <summary>Gets the override for damage resistance, if supplied.</summary>
        public float? Resistance { get; }
        /// <summary>Gets the ID of the build menu category.</summary>
        public ContentId Category { get; }
        /// <summary>Gets the placement mode for this part.</summary>
        public PlacementSurface Surface { get; }
        /// <summary>Gets the structural socket used for mounting, if supplied.</summary>
        public string? Mount { get; }
        /// <summary>Gets the collider boxes declared on the part builder.</summary>
        public IReadOnlyList<BoxColliderDefinition> Colliders { get; }
        /// <summary>Gets the authored structural and cable sockets.</summary>
        public IReadOnlyList<SocketDefinition> Sockets { get; }
        /// <summary>Gets the socket pairs connected internally by the part.</summary>
        public IReadOnlyList<SocketRelay> SocketRelays { get; }
        /// <summary>Gets the points to which other compatible jigsaw parts can attach.</summary>
        public IReadOnlyList<JigsawEndpointDefinition> JigsawPoints { get; }
        /// <summary>Gets the nodes used to attach this part to compatible jigsaw points.</summary>
        public IReadOnlyList<JigsawEndpointDefinition> JigsawNodes { get; }
        /// <summary>Gets whether the part supplies native chest storage.</summary>
        public bool HasNativeStorage { get; }
        /// <summary>Gets the item costs for building this part.</summary>
        public IReadOnlyList<ItemCost> Costs { get; }
        /// <summary>Gets the research IDs required to build this part.</summary>
        public IReadOnlyList<ContentId> Research { get; }
        /// <summary>Gets the component configurations in dependency order.</summary>
        public IReadOnlyList<ComponentSpec> Components { get; }
        internal IReadOnlyDictionary<string, PortDirection> ResourcePorts { get; init; } = null!;
        /// <summary>Gets the metadata supplied by the mod.</summary>
        public ComponentConfiguration Metadata { get; }
    }
}
