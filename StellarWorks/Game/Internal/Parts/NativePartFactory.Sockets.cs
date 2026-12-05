using Ships.Cables.VisualObjects;
using Ships.Interface.Model;
using Ships.Interface.Model.Parts;
using Ships.Interface.Model.Parts.Common;
using Ships.Interface.Settings;
using Ships.Parts.Common;
using StellarWorks.Content;
using StellarWorks.Game.Assets;
using StellarWorks.Parts;
using UnityEngine;
using Object = UnityEngine.Object;

namespace StellarWorks.Game.Internal
{
    internal sealed partial class NativePartFactory
    {
        internal bool TrySocketPosition(SocketObject socket, out Vector3 position) =>
            _socketPositions.TryGetValue(socket, out position);

        private void CacheSocketVisuals()
        {
            var stockParts = UnityEngine.Resources.FindObjectsOfTypeAll<PartSettings>()
                .Where(settings => settings != null &&
                    settings.id < RegistryMappings.First(RegistryKind.Part) && settings.part != null)
                .OrderBy(settings => settings.id);

            foreach (var settings in stockParts)
            {
                foreach (var socket in settings.part.GetComponentsInChildren<SocketObject>(includeInactive: true))
                {
                    if (_socketVisuals.ContainsKey(socket.Type))
                    {
                        continue;
                    }

                    var expectedName = socket.Type switch
                    {
                        CableType.Power => "PowerSocketVisual",
                        CableType.Fluid => "FuelSocketVisuals",
                        CableType.Signal => "SignalSocketVisual",
                        _ => null
                    };
                    var visual = socket.visualObject;
                    if (expectedName == null || visual == null || visual.name != expectedName || !visual.activeSelf)
                    {
                        continue;
                    }

                    var visualComponents = visual.GetComponentsInChildren<Component>(includeInactive: true);
                    if (!visualComponents.All(component => component is Transform or MeshFilter or MeshRenderer))
                    {
                        continue;
                    }

                    var renderers = visual.GetComponentsInChildren<MeshRenderer>(includeInactive: true);
                    if (!renderers.Any(renderer => renderer.enabled && !renderer.forceRenderingOff &&
                        renderer.GetComponent<MeshFilter>()?.sharedMesh != null))
                    {
                        continue;
                    }

                    _socketVisuals.Add(socket.Type, visual);
                    if (_socketVisuals.Count == 3)
                    {
                        return;
                    }
                }
            }
        }

        private void BuildSockets(Transform part, PartGeometry geometry, PartDefinition definition)
        {
            if (geometry.Sockets.Any(socket => socket.Kind != SocketKind.Structural))
            {
                Child(part, "Interactions").AddComponent<DefaultShipPartInteractions>();
            }

            var nativeSockets = new Dictionary<string, SocketObject>(StringComparer.Ordinal);
            for (var index = 0; index < geometry.Sockets.Count; index++)
            {
                var socket = geometry.Sockets[index];
                var authored = definition.Sockets[index];
                var anchor = Child(part, socket.Id);
                anchor.transform.SetLocalPositionAndRotation(
                    UnityModels.Vector(socket.Position), UnityModels.Rotation(socket.Rotation));
                if (socket.Kind == SocketKind.Structural)
                {
                    continue;
                }

                var cableType = socket.Kind switch
                {
                    SocketKind.Fluid => CableType.Fluid,
                    SocketKind.Power => CableType.Power,
                    SocketKind.Signal => CableType.Signal,
                    _ => throw new InvalidOperationException("Unknown resource socket.")
                };
                var nativeSocket = anchor.AddComponent<SocketObject>();
                _socketId.SetValue(nativeSocket, socket.Slot!.Value);
                _socketType.SetValue(nativeSocket, cableType);
                _socketRelays.SetValue(nativeSocket, Array.Empty<SocketObject>());
                nativeSockets.Add(socket.Id, nativeSocket);
                nativeSocket.shouldCreateFluidBufferWhenTouchingAnotherSocket =
                    cableType == CableType.Fluid && authored.CreateFluidBufferOnContact;

                var prototypes = Child(part, socket.Id + " prototypes");
                prototypes.SetActive(false);
                if (!_socketVisuals.TryGetValue(cableType, out var visual))
                {
                    _framework.Log($"No stock {cableType} socket visual is available for custom parts on this game build.");
                    _socketVisuals.Add(cableType, null);
                }
                nativeSocket.visualObject = visual != null
                    ? Object.Instantiate(visual, prototypes.transform, false)
                    : Child(prototypes.transform, socket.Id + " visual");
                if (authored.TintRgb is { } rgb)
                {
                    nativeSocket.visualObject.AddComponent<NativeSocketTint>().SetColor(
                    new Color32((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 255));
                }

                var interaction = Child(prototypes.transform, socket.Id + " interaction");
                nativeSocket.interactive = interaction;
                interaction.layer = RequireLayer("Interactable");
                interaction.tag = "Interactable";
                var collider = interaction.AddComponent<SphereCollider>();
                collider.radius = .12f;
                collider.isTrigger = true;
                interaction.AddComponent<SocketInteractionObject>().cableType = cableType;
                if (!string.IsNullOrWhiteSpace(socket.Label))
                {
                    interaction.AddComponent<NativeSocketLabel>().SetLabel(socket.Label!);
                }
                _socketPositions.Add(nativeSocket, anchor.transform.localPosition);
            }

            foreach (var relay in definition.SocketRelays)
            {
                var first = nativeSockets[relay.First];
                var second = nativeSockets[relay.Second];
                _socketRelays.SetValue(first, new[] { second });
                _socketRelays.SetValue(second, new[] { first });
            }
        }
    }

    internal sealed class NativeSocketTint : MonoBehaviour
    {
        [SerializeField] private Color _color = Color.white;

        internal void SetColor(Color color)
        {
            _color = color;
            Paint();
        }

        private void Awake() => Paint();

        private void Paint()
        {
            var properties = new MaterialPropertyBlock();
            foreach (var renderer in GetComponentsInChildren<Renderer>(includeInactive: true))
            {
                renderer.GetPropertyBlock(properties);
                properties.SetColor("_BaseColor", _color);
                properties.SetColor("_Color", _color);
                renderer.SetPropertyBlock(properties);
            }
        }
    }
}
