using System.Numerics;
using StellarWorks.API;
using StellarWorks.Assets;
using StellarWorks.Content;
using StellarWorks.Core;
using StellarWorks.Resources;
using System.Collections.ObjectModel;

namespace StellarWorks.Parts
{
    public sealed class PartBuilder
    {
        private readonly PartRegistry _registry;
        internal ContentId Id { get; }
        internal string Name { get; private set; }
        internal string Description { get; private set; } = "";
        internal string? NameKey { get; private set; }
        internal string? DescriptionKey { get; private set; }
        internal AssetReference? Model { get; private set; }
        internal ushort? NativeModelPartId { get; private set; }
        internal AssetReference? Icon { get; private set; }
        internal Vector3 Size { get; private set; } = Vector3.One;
        internal float Mass { get; private set; } = 1;
        internal float? Resistance { get; private set; }
        internal ContentId Category { get; private set; } = PartRegistry.StructureCategory;
        internal PlacementSurface Surface { get; private set; } = PlacementSurface.Floor;
        internal string? Mount { get; private set; }
        internal List<BoxColliderDefinition> Colliders { get; } = new();
        internal List<SocketDefinition> Sockets { get; } = new();
        internal List<SocketRelay> SocketRelays { get; } = new();
        internal List<JigsawEndpointDefinition> JigsawPoints { get; } = new();
        internal List<JigsawEndpointDefinition> JigsawNodes { get; } = new();
        internal bool HasNativeStorage { get; private set; }
        internal List<ItemCost> Costs { get; } = new();
        internal List<ContentId> Research { get; } = new();
        internal List<ComponentSpec> Components { get; } = new();
        internal ComponentConfiguration Metadata { get; private set; } = ComponentConfiguration.Empty;

        internal PartBuilder(PartRegistry registry, ContentId id) => (_registry, Id, Name) = (registry, id, id.Name);

        public PartBuilder WithName(string name)
        {
            Name = name;
            return this;
        }
        public PartBuilder WithDescription(string description)
        {
            Description = description;
            return this;
        }
        public PartBuilder WithLocalization(string? nameKey, string? descriptionKey)
        {
            NameKey = nameKey;
            DescriptionKey = descriptionKey;
            return this;
        }

        public PartBuilder WithModel(string path)
        {
            Model = AssetReference.Parse(Id.Owner, path);
            return this;
        }
        internal PartBuilder WithNativeModel(ushort partId)
        {
            NativeModelPartId = partId;
            return this;
        }
        public PartBuilder WithIcon(string path)
        {
            Icon = AssetReference.Parse(Id.Owner, path);
            return this;
        }
        public PartBuilder WithSize(Vector3 size)
        {
            Size = size;
            return this;
        }
        public PartBuilder WithMass(float mass)
        {
            Mass = mass;
            return this;
        }
        public PartBuilder WithResistance(float resistance)
        {
            Resistance = resistance;
            return this;
        }
        public PartBuilder WithCategory(string id)
        {
            Category = id == "structure" ? PartRegistry.StructureCategory : ContentId.Qualify(Id.Owner, id);
            return this;
        }

        public PartBuilder WithPlacement(PlacementSurface surface, string? mount = null)
        {
            Surface = surface;
            Mount = mount;
            return this;
        }

        public PartBuilder WithCollider(BoxColliderDefinition collider)
        {
            Colliders.Add(collider);
            return this;
        }
        public PartBuilder WithSocket(SocketDefinition socket)
        {
            Sockets.Add(socket);
            return this;
        }
        public PartBuilder WithJigsawPoint(JigsawEndpointDefinition point)
        {
            JigsawPoints.Add(point);
            return this;
        }
        public PartBuilder WithJigsawNode(JigsawEndpointDefinition node)
        {
            JigsawNodes.Add(node);
            return this;
        }
        public PartBuilder WithSocketRelay(string first, string second)
        {
            SocketRelays.Add(new SocketRelay(first, second));
            return this;
        }
        public PartBuilder WithNativeStorage()
        {
            HasNativeStorage = true;
            return this;
        }
        public PartBuilder WithCost(ContentId item, int quantity)
        {
            Costs.Add(new ItemCost(item, quantity));
            return this;
        }
        public PartBuilder RequiresResearch(ContentId research)
        {
            Research.Add(research);
            return this;
        }

        public PartBuilder WithMetadata(ComponentConfiguration metadata)
        {
            Metadata = metadata;
            return this;
        }

        public PartBuilder AddComponent(ContentId type, ComponentConfiguration? configuration = null)
        {
            Components.Add(new ComponentSpec(type, configuration ?? ComponentConfiguration.Empty));
            return this;
        }

        public PartBuilder AddComponent<T>(ComponentConfiguration? configuration = null) where T : PartComponent =>
            AddComponent(_registry.Components.IdOf<T>(), configuration);

        public PartDefinition Register() => _registry.Register(this);
    }

    public sealed class PartRegistration
    {
        private readonly PartRegistry _registry;
        private readonly string _owner;

        internal PartRegistration(PartRegistry registry, string owner) => (_registry, _owner) = (registry, owner);

        public PartBuilder Create(string name) => new(_registry, new ContentId(_owner, name));

        public ContentId RegisterCategory(string name, string displayName)
        {
            var id = new ContentId(_owner, name);
            _registry.Content.BuildCategories.Add(new CategoryDefinition(id, displayName));
            return id;
        }
    }

    internal sealed class PartRegistry
    {
        internal static readonly ContentId StructureCategory = new("stellarworks", "structure");
        private readonly SortedDictionary<ContentId, PartDefinition> _parts = new();

        internal PartRegistry(AssetPaths assets, ComponentRegistry components, ContentRegistry content)
        {
            (Assets, Components, Content) = (assets, components, content);
            Inspection = new ReadOnlyDictionary<ContentId, PartDefinition>(_parts);
        }
        internal AssetPaths Assets { get; }
        internal ComponentRegistry Components { get; }
        internal ContentRegistry Content { get; }
        internal bool Frozen { get; set; }
        internal IReadOnlyDictionary<ContentId, PartDefinition> Definitions => _parts;
        internal IReadOnlyDictionary<ContentId, PartDefinition> Inspection { get; }

        internal PartDefinition Register(PartBuilder builder)
        {
            CheckOpen();
            var id = builder.Id;
            if (_parts.ContainsKey(id))
            {
                throw new InvalidOperationException($"Duplicate part '{id}'.");
            }
            void Require(bool condition, string message)
            {
                if (!condition)
                {
                    throw new InvalidDataException($"Part '{id}' {message}");
                }
            }

            Require(!string.IsNullOrWhiteSpace(builder.Name) && builder.Name.Length <= 120, "needs a display name of at most 120 characters.");
            Require(Localization.LocalizationService.IsContentKey(builder.NameKey) && Localization.LocalizationService.IsContentKey(builder.DescriptionKey),
                "has an invalid localization key. Use a mod-local key or a native Table/Entry reference.");
            if (builder.NativeModelPartId.HasValue)
            {
                Require(builder.Model == null && builder.Colliders.Count == 0, "uses its native model and collision bounds.");
            }
            else
            {
                Require(builder.Model != null, "needs a glTF model.");
                Require(ModelAsset.Supports(builder.Model!.Path), "needs a .glb or self-contained .gltf model.");
                Assets.Validate(builder.Model);
                Require(builder.Colliders.Count is > 0 and <= 64, "needs 1–64 explicit collider boxes.");
            }
            if (builder.Icon != null)
            {
                Require(Path.GetExtension(builder.Icon.Path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg", "icon needs PNG or JPEG.");
                Assets.Validate(builder.Icon);
            }
            Require(Positive(builder.Size), "has invalid physical dimensions.");
            Require(Positive(builder.Mass), "needs positive finite mass.");
            Require(builder.Resistance == null || Positive(builder.Resistance.Value), "needs positive finite resistance when specified.");
            Require(builder.Category.IsValid, "has an invalid build category.");
            Require(Enum.IsDefined(typeof(PlacementSurface), builder.Surface), "has an unsupported placement surface.");
            foreach (var box in builder.Colliders)
            {
                Require(box != null && Positive(box.Size) && Finite(box.Center) && (box.Node == null || ValidNode(box.Node)), "has an invalid collider.");
            }

            Require(builder.Sockets.Count <= 64, "has too many sockets.");
            var socketNames = new HashSet<string>(StringComparer.Ordinal);
            var slots = new HashSet<byte>();
            foreach (var socket in builder.Sockets)
            {
                Require(socket != null && socketNames.Add(ContentId.Segment(socket.Id, nameof(socket.Id))) &&
                    Enum.IsDefined(typeof(SocketKind), socket.Kind), "has an invalid or duplicate socket.");
                Require(Finite(socket!.Position), $"has a nonfinite position for socket '{socket.Id}'.");
                var rotationLength = socket.Rotation.LengthSquared();
                Require(float.IsFinite(rotationLength) && rotationLength > 0, $"needs a finite, nonzero rotation for socket '{socket.Id}'.");
                Require(socket!.Kind == SocketKind.Structural ? socket.Slot == null :
                    socket.Slot.HasValue && slots.Add(socket.Slot.Value), $"needs a unique cable slot for socket '{socket.Id}'.");
                Require(socket.TintRgb is null or <= 0xffffff && (socket.TintRgb == null || socket.Kind != SocketKind.Structural),
                    $"needs a 24-bit cable socket tint for '{socket.Id}'.");
            }

            Require(slots.All(slot => slot < slots.Count), "needs contiguous cable slots beginning at zero.");
            var relayed = new HashSet<string>(StringComparer.Ordinal);
            foreach (var relay in builder.SocketRelays)
            {
                var first = builder.Sockets.FirstOrDefault(socket => socket.Id == relay.First);
                var second = builder.Sockets.FirstOrDefault(socket => socket.Id == relay.Second);
                Require(first != null && second != null && first.Kind == second.Kind &&
                    first.Kind is SocketKind.Fluid or SocketKind.Power && relayed.Add(relay.First) && relayed.Add(relay.Second),
                    $"needs distinct, same-kind power or fluid sockets in relay '{relay.First}' ↔ '{relay.Second}'.");
            }

            if (builder.Mount != null)
            {
                Require(builder.Sockets.Any(socket => socket.Id == builder.Mount && socket.Kind == SocketKind.Structural),
                $"references an undeclared structural mount '{builder.Mount}'.");
            }

            Require(builder.Surface != PlacementSurface.Jigsaw || builder.JigsawNodes.Count > 0,
                "needs at least one node for jigsaw placement.");
            foreach (var endpoint in builder.JigsawPoints.Concat(builder.JigsawNodes))
            {
                Require(endpoint != null && endpoint.Id.IsValid && Finite(endpoint.Position), "has an invalid jigsaw endpoint.");
                Require(Positive(endpoint!.Rotation.LengthSquared()), $"needs a finite, nonzero rotation for jigsaw endpoint '{endpoint.Id}'.");
            }
            foreach (var point in builder.JigsawPoints)
            {
                Require(point.ForcedRollDegrees is not { } roll || float.IsFinite(roll), $"needs a finite forced roll for jigsaw point '{point.Id}'.");
            }
            var chainPoints = new HashSet<ContentId>();
            foreach (var point in builder.JigsawPoints)
            {
                Require(!point.ExtendChainOnAim || chainPoints.Add(point.Id), $"needs only one chain continuation for '{point.Id}'.");
            }

            Require(ContentRegistry.ValidCosts(builder.Costs), "has invalid or duplicate construction costs (1–255 each).");
            Require(builder.Research.All(id => ContentRegistry.ValidReference(id, ushort.MaxValue)) &&
                builder.Research.Distinct().Count() == builder.Research.Count, "has invalid or duplicate research requirements.");
            Require(builder.Metadata != null, "has invalid metadata.");

            var components = Components.Validate(id, builder.Components);
            var ports = ResourceDefinitions.Bind(builder, components, Components);
            var definition = new PartDefinition(builder, components) { ResourcePorts = ports };
            _parts.Add(id, definition);
            return definition;
        }

        private void CheckOpen()
        {
            Content.CheckOpen();
            if (Frozen)
            {
                throw new InvalidOperationException("Part registration has closed.");
            }
        }

        private static bool ValidNode(string node) => !string.IsNullOrWhiteSpace(node) && node.Length <= 256;
        private static bool Positive(float number) => float.IsFinite(number) && number > 0;
        private static bool Positive(Vector3 vector) => Positive(vector.X) && Positive(vector.Y) && Positive(vector.Z);
        private static bool Finite(Vector3 vector) => float.IsFinite(vector.X) && float.IsFinite(vector.Y) && float.IsFinite(vector.Z);
    }
}
