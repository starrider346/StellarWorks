using System.Numerics;
using StellarWorks.API;
using StellarWorks.Assets;
using StellarWorks.Content;
using StellarWorks.Core;
using StellarWorks.Resources;
using System.Collections.ObjectModel;

namespace StellarWorks.Parts
{
    /// <summary>Builds a part definition before validation and registration with <see cref="Register"/>.</summary>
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

        /// <summary>Sets the fallback display name.</summary>
        /// <param name="name">A nonempty name of at most 120 characters.</param>
        /// <returns>This builder.</returns>
        public PartBuilder WithName(string name)
        {
            Name = name;
            return this;
        }
        /// <summary>Sets the fallback description shown for the part.</summary>
        /// <param name="description">The description text.</param>
        /// <returns>This builder.</returns>
        public PartBuilder WithDescription(string description)
        {
            Description = description;
            return this;
        }
        /// <summary>Sets localization keys for the name and description.</summary>
        /// <param name="nameKey">A mod-local key, native table entry, or <see langword="null"/> to use the fallback name.</param>
        /// <param name="descriptionKey">A mod-local key, native table entry, or <see langword="null"/> to use the fallback description.</param>
        /// <returns>This builder.</returns>
        public PartBuilder WithLocalization(string? nameKey, string? descriptionKey)
        {
            NameKey = nameKey;
            DescriptionKey = descriptionKey;
            return this;
        }

        /// <summary>Assigns the glTF model used to render this part.</summary>
        /// <param name="path">The relative or qualified path to a <c>.glb</c> or self-contained <c>.gltf</c> asset.</param>
        /// <returns>This builder.</returns>
        public PartBuilder WithModel(string path)
        {
            Model = AssetReference.Parse(Id.Owner, path);
            return this;
        }

        /// <summary>Uses a stock part's model and collision geometry for this part.</summary>
        /// <param name="partId">The numeric ID of a StellarDrive part with a standalone visual prefab.</param>
        /// <returns>This builder.</returns>
        /// <remarks>The source part is resolved when a world loads. The builder supplies the new part's
        /// sockets, placement, costs, research and gameplay components. Moving colliders use their authored pose.</remarks>
        public PartBuilder FromNativePart(ushort partId)
        {
            NativeModelPartId = partId;
            return this;
        }
        /// <summary>Assigns an image for the build menu icon.</summary>
        /// <param name="path">The relative or qualified asset path to a PNG or JPEG image.</param>
        /// <returns>This builder.</returns>
        public PartBuilder WithIcon(string path)
        {
            Icon = AssetReference.Parse(Id.Owner, path);
            return this;
        }
        /// <summary>Sets the physical dimensions of the part.</summary>
        /// <param name="size">The positive finite dimensions on each axis.</param>
        /// <returns>This builder.</returns>
        public PartBuilder WithSize(Vector3 size)
        {
            Size = size;
            return this;
        }
        /// <summary>Sets the part mass.</summary>
        /// <param name="mass">A positive finite mass in game units.</param>
        /// <returns>This builder.</returns>
        public PartBuilder WithMass(float mass)
        {
            Mass = mass;
            return this;
        }
        /// <summary>Overrides the part's damage resistance.</summary>
        /// <param name="resistance">A positive finite resistance.</param>
        /// <returns>This builder.</returns>
        public PartBuilder WithResistance(float resistance)
        {
            Resistance = resistance;
            return this;
        }
        /// <summary>Selects the category used in the build menu.</summary>
        /// <param name="id">The category's qualified or mod-local ID. Use <c>structure</c> for the default StellarWorks category.</param>
        /// <returns>This builder.</returns>
        public PartBuilder WithCategory(string id)
        {
            Category = id == "structure" ? PartRegistry.StructureCategory : ContentId.Qualify(Id.Owner, id);
            return this;
        }

        /// <summary>Sets the part's placement behavior and optional mounting socket.</summary>
        /// <param name="surface">The supported placement mode.</param>
        /// <param name="mount">The ID of a declared structural socket used to align the part, if supplied.</param>
        /// <returns>This builder.</returns>
        public PartBuilder WithPlacement(PlacementSurface surface, string? mount = null)
        {
            Surface = surface;
            Mount = mount;
            return this;
        }

        /// <summary>Adds a collider box to the part definition.</summary>
        /// <param name="collider">The box in part or model-node coordinates. glTF parts require 1–64 boxes.</param>
        /// <returns>This builder.</returns>
        public PartBuilder WithCollider(BoxColliderDefinition collider)
        {
            Colliders.Add(collider);
            return this;
        }
        /// <summary>Adds a structural or cable socket.</summary>
        /// <param name="socket">A socket with a unique local ID. Cable sockets require contiguous slot indices starting at zero.</param>
        /// <returns>This builder.</returns>
        public PartBuilder WithSocket(SocketDefinition socket)
        {
            Sockets.Add(socket);
            return this;
        }
        /// <summary>Adds a point to which a compatible jigsaw node can attach.</summary>
        /// <param name="point">The point definition in the part model's coordinates.</param>
        /// <returns>This builder.</returns>
        public PartBuilder WithJigsawPoint(JigsawEndpointDefinition point)
        {
            JigsawPoints.Add(point);
            return this;
        }
        /// <summary>Adds a node that can attach this part to a compatible jigsaw point.</summary>
        /// <param name="node">The node definition in the part model's coordinates. Jigsaw parts require at least one node.</param>
        /// <returns>This builder.</returns>
        public PartBuilder WithJigsawNode(JigsawEndpointDefinition node)
        {
            JigsawNodes.Add(node);
            return this;
        }
        /// <summary>Adds an internal connection between two declared sockets.</summary>
        /// <param name="first">The first fluid or power socket ID.</param>
        /// <param name="second">A distinct socket ID of the same kind.</param>
        /// <returns>This builder.</returns>
        /// <remarks>Each socket can belong to one relay.</remarks>
        public PartBuilder WithSocketRelay(string first, string second)
        {
            SocketRelays.Add(new SocketRelay(first, second));
            return this;
        }
        /// <summary>Enables native chest inventory on the part.</summary>
        /// <returns>This builder.</returns>
        public PartBuilder WithNativeStorage()
        {
            HasNativeStorage = true;
            return this;
        }
        /// <summary>Adds an item cost for building the part.</summary>
        /// <param name="item">The native or registered solid item ID. Add each item once.</param>
        /// <param name="quantity">The required quantity, from 1 to 255.</param>
        /// <returns>This builder.</returns>
        public PartBuilder WithCost(ContentId item, int quantity)
        {
            Costs.Add(new ItemCost(item, quantity));
            return this;
        }
        /// <summary>Adds a technology that must be unlocked to build the part.</summary>
        /// <param name="research">A native or registered research ID.</param>
        /// <returns>This builder.</returns>
        public PartBuilder RequiresResearch(ContentId research)
        {
            Research.Add(research);
            return this;
        }

        /// <summary>Attaches custom metadata to the part definition.</summary>
        /// <param name="metadata">The configuration object made available on the registered definition.</param>
        /// <returns>This builder.</returns>
        public PartBuilder WithMetadata(ComponentConfiguration metadata)
        {
            Metadata = metadata;
            return this;
        }

        /// <summary>Attaches a registered component by ID.</summary>
        /// <param name="type">The registered component ID.</param>
        /// <param name="configuration">The values passed to its factory. Omit to use an empty configuration.</param>
        /// <returns>This builder.</returns>
        public PartBuilder AddComponent(ContentId type, ComponentConfiguration? configuration = null)
        {
            Components.Add(new ComponentSpec(type, configuration ?? ComponentConfiguration.Empty));
            return this;
        }

        /// <summary>Attaches a registered component by its CLR type.</summary>
        /// <typeparam name="T">The type used when registering the component.</typeparam>
        /// <param name="configuration">The values passed to its factory. Omit to use an empty configuration.</param>
        /// <returns>This builder.</returns>
        /// <exception cref="InvalidOperationException"><typeparamref name="T"/> has no registered component ID.</exception>
        public PartBuilder AddComponent<T>(ComponentConfiguration? configuration = null) where T : PartComponent =>
            AddComponent(_registry.Components.IdOf<T>(), configuration);

        /// <summary>Validates and registers the configured part on the game thread during mod initialization.</summary>
        /// <returns>The registered part definition.</returns>
        /// <exception cref="InvalidDataException">The part definition violates a registration constraint.</exception>
        /// <exception cref="InvalidOperationException">Registration is closed, the ID is already in use, the component configuration was rejected, or the call is on a different thread.</exception>
        public PartDefinition Register() => _registry.Register(this);
    }

    /// <summary>Creates part builders and build menu categories under a mod namespace.</summary>
    public sealed class PartRegistration
    {
        private readonly PartRegistry _registry;
        private readonly string _owner;

        internal PartRegistration(PartRegistry registry, string owner) => (_registry, _owner) = (registry, owner);

        /// <summary>Starts a definition for a new part.</summary>
        /// <param name="name">The part's local ID, which is also its initial display name.</param>
        /// <returns>A builder to configure and register the part.</returns>
        public PartBuilder Create(string name) => new(_registry, new ContentId(_owner, name));

        /// <summary>Registers a category with default display settings in the build menu.</summary>
        /// <param name="name">The category's local ID.</param>
        /// <param name="displayName">The fallback category label.</param>
        /// <returns>The new category ID. Pass its string form to <see cref="PartBuilder.WithCategory"/>.</returns>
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
            Require((builder.Model != null) != builder.NativeModelPartId.HasValue,
                "needs exactly one model source. Use WithModel or FromNativePart.");
            if (builder.NativeModelPartId.HasValue)
            {
                Require(builder.Colliders.Count == 0, "uses the source native part's colliders. Remove the explicit collider boxes.");
            }
            else
            {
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
