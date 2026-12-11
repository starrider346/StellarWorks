using SharpGLTF.Schema2;
using StellarWorks.Assets;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;
using GltfMaterial = SharpGLTF.Schema2.Material;
using MathVector = System.Numerics.Vector3;
using Material = UnityEngine.Material;
using Mesh = UnityEngine.Mesh;
using TextureWrapMode = UnityEngine.TextureWrapMode;

namespace StellarWorks.Game.Assets
{
    internal sealed class UnityModels : IDisposable
    {
        private readonly Dictionary<(ModelAsset Model, bool UsePlanetLighting), ResourceSet> _resources = new();
        private readonly HashSet<Mesh> _runtimeMeshes = new();
        private readonly int _thread = Environment.CurrentManagedThreadId;

        internal void Instantiate(ModelAsset model, Transform parent, System.Numerics.Matrix4x4 offset) =>
            Instantiate(model, parent, offset, usePlanetLighting: false);

        internal void Instantiate(ModelAsset model, Transform parent, System.Numerics.Matrix4x4 offset, bool usePlanetLighting)
        {
            var key = (model, usePlanetLighting);
            if (!_resources.TryGetValue(key, out var resources))
            {
                resources = new ResourceSet(_runtimeMeshes)
                {
                    PlanetShader = usePlanetLighting ? Shader.Find("Custom/PlanetObject") : null
                };
                _resources.Add(key, resources);
            }

            var root = new GameObject("Model").transform;
            root.SetParent(parent, false);
            SetTransform(root, offset);
            foreach (var node in model.Roots)
            {
                AddNode(node, root, resources);
            }
        }

        private static void AddNode(ModelNode node, Transform parent, ResourceSet resources)
        {
            var child = new GameObject(node.Name).transform;
            child.SetParent(parent, false);
            SetTransform(child, node.LocalTransform);
            if (node.Source.Mesh != null)
            {
                foreach (var primitive in node.Source.Mesh.Primitives)
                {
                    var renderer = new GameObject($"Primitive {primitive.LogicalIndex}");
                    renderer.transform.SetParent(child, false);
                    renderer.AddComponent<MeshFilter>().sharedMesh = resources.Mesh(primitive);
                    renderer.AddComponent<MeshRenderer>().sharedMaterial = resources.Material(primitive.Material);
                }
            }

            foreach (var descendant in node.Children)
            {
                AddNode(descendant, child, resources);
            }
        }

        internal static Vector3 Vector(MathVector value) => new(value.X, value.Y, value.Z);
        internal static Quaternion Rotation(System.Numerics.Quaternion value) => new(value.X, value.Y, value.Z, value.W);
        internal bool OwnsMesh(Mesh mesh) => _runtimeMeshes.Contains(mesh);

        internal static void SetTransform(Transform transform, System.Numerics.Matrix4x4 matrix)
        {
            var (scale, rotation, position) = ModelTransforms.Decompose(matrix);
            transform.SetLocalPositionAndRotation(Vector(position), Rotation(rotation));
            transform.localScale = Vector(scale);
        }

        public void Dispose()
        {
            foreach (var resources in _resources.Values)
            {
                resources.Dispose();
            }
            _resources.Clear();
            _runtimeMeshes.Clear();
        }

        private sealed class ResourceSet : IDisposable
        {
            private readonly List<Object> _objects = new();
            private readonly HashSet<Mesh> _runtimeMeshes;
            private readonly Dictionary<MeshPrimitive, Mesh> _meshes = new();
            private readonly Dictionary<int, Material> _materials = new();
            private readonly Dictionary<(int, bool), Texture2D> _textures = new();

            internal ResourceSet(HashSet<Mesh> runtimeMeshes) => _runtimeMeshes = runtimeMeshes;

            internal Shader? PlanetShader { get; init; }

            private T Own<T>(T resource) where T : Object
            {
                _objects.Add(resource);
                return resource;
            }

            internal Mesh Mesh(MeshPrimitive primitive)
            {
                if (_meshes.TryGetValue(primitive, out var mesh))
                {
                    return mesh;
                }
                var positions = primitive.GetVertexAccessor("POSITION")?.AsVector3Array()
                    ?? throw new InvalidDataException("A glTF mesh primitive needs positions.");
                var triangles = primitive.GetTriangleIndices().SelectMany(face => new[] { face.Item1, face.Item3, face.Item2 }).ToArray();
                if (triangles.Length == 0)
                {
                    throw new InvalidDataException("Only triangulated glTF primitives can be rendered.");
                }
                var normals = primitive.GetVertexAccessor("NORMAL")?.AsVector3Array();
                var texcoords = primitive.GetVertexAccessor("TEXCOORD_0")?.AsVector2Array();
                var tangents = primitive.GetVertexAccessor("TANGENT")?.AsVector4Array();
                mesh = Own(new Mesh { name = primitive.LogicalParent.Name ?? "StellarWorks GLB mesh" });
                if (positions.Count > ushort.MaxValue)
                {
                    mesh.indexFormat = IndexFormat.UInt32;
                }
                mesh.vertices = positions.Select(position => new Vector3(-position.X, position.Y, position.Z)).ToArray();
                if (normals != null)
                {
                    mesh.normals = normals.Select(normal => new Vector3(-normal.X, normal.Y, normal.Z)).ToArray();
                }
                if (texcoords != null)
                {
                    mesh.uv = texcoords.Select(uv => new Vector2(uv.X, 1 - uv.Y)).ToArray();
                }
                mesh.triangles = triangles;
                if (normals == null)
                {
                    mesh.RecalculateNormals();
                }
                if (tangents != null)
                {
                    mesh.tangents = tangents.Select(tangent => new Vector4(-tangent.X, tangent.Y, tangent.Z, -tangent.W)).ToArray();
                }
                else if (texcoords != null && primitive.Material?.FindChannel("Normal")?.Texture != null)
                {
                    mesh.RecalculateTangents();
                    var generated = mesh.tangents;
                    for (var i = 0; i < generated.Length; i++)
                    {
                        generated[i].w *= -1;
                    }
                    mesh.tangents = generated;
                }
                mesh.UploadMeshData(false);
                _meshes.Add(primitive, mesh);
                _runtimeMeshes.Add(mesh);
                return mesh;
            }

            internal Material Material(GltfMaterial? source)
            {
                var index = source?.LogicalIndex ?? -1;
                if (_materials.TryGetValue(index, out var material))
                {
                    return material;
                }
                var metal = source?.FindChannel("MetallicRoughness");
                var normal = source?.FindChannel("Normal");
                var occlusion = source?.FindChannel("Occlusion");
                var usePlanetShader = PlanetShader != null && (source == null || source.Alpha == AlphaMode.OPAQUE) &&
                    metal?.Texture == null && occlusion?.Texture == null &&
                    (normal?.Texture == null || normal.Value.GetFactor("NormalScale") == 1f);
                var shader = usePlanetShader ? PlanetShader : Shader.Find("Universal Render Pipeline/Lit");
                if (shader == null)
                {
                    throw new InvalidOperationException("The player does not expose the URP Lit shader.");
                }
                material = Own(new Material(shader) { name = source?.Name ?? "StellarWorks GLB material" });

                var baseColor = source?.FindChannel("BaseColor");
                material.SetColor(usePlanetShader ? "_Color" : "_BaseColor",
                    Color(baseColor?.Color ?? System.Numerics.Vector4.One));
                if (TextureOf(baseColor, linear: false) is { } albedo)
                {
                    material.SetTexture(usePlanetShader ? "_Albedo" : "_BaseMap", albedo);
                }

                var metallic = metal?.GetFactor("MetallicFactor") ?? 1f;
                var roughness = metal?.GetFactor("RoughnessFactor") ?? 1f;
                material.SetFloat(usePlanetShader ? "_Metalness" : "_Metallic", metallic);
                material.SetFloat(usePlanetShader ? "_Roughness" : "_Smoothness", usePlanetShader ? roughness : 1 - roughness);
                if (TextureOf(metal, linear: true) is { } packed)
                {
                    var mapped = Repack(packed, "Metallic smoothness",
                        pixel => new Color32(Channel(pixel.b * metallic), 0, 0, Channel(255 - pixel.g * roughness)));
                    material.SetTexture("_MetallicGlossMap", mapped);
                    material.SetFloat("_Smoothness", 1);
                    material.EnableKeyword("_METALLICSPECGLOSSMAP");
                }

                if (TextureOf(normal, linear: true) is { } bump)
                {
                    material.SetTexture(usePlanetShader ? "_Normal" : "_BumpMap", Repack(bump, "Normal", pixel =>
                        new Color32(pixel.r, pixel.g, pixel.b, byte.MaxValue)));
                    if (!usePlanetShader)
                    {
                        material.SetFloat("_BumpScale", normal!.Value.GetFactor("NormalScale"));
                        material.EnableKeyword("_NORMALMAP");
                    }
                }

                if (TextureOf(occlusion, linear: true) is { } occlusionMap)
                {
                    material.SetTexture("_OcclusionMap", Repack(occlusionMap, "Occlusion", pixel =>
                        new Color32(0, pixel.r, 0, byte.MaxValue)));
                    material.SetFloat("_OcclusionStrength", occlusion!.Value.GetFactor("OcclusionStrength"));
                    material.EnableKeyword("_OCCLUSIONMAP");
                }

                if (!usePlanetShader)
                {
                    material.EnableKeyword("_EMISSION");
                }
                var emissive = source?.FindChannel("Emissive");
                if (emissive.HasValue)
                {
                    var color = Color(emissive.Value.Color);
                    var texture = TextureOf(emissive, linear: false);
                    if (texture != null)
                    {
                        material.SetTexture("_EmissionMap", texture);
                    }
                    material.SetColor("_EmissionColor", color);
                    if (color.maxColorComponent > 0)
                    {
                        material.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
                    }
                }

                if (source?.DoubleSided == true)
                {
                    material.SetFloat(usePlanetShader ? "_CullMode" : "_Cull", (float)CullMode.Off);
                }
                ApplyAlpha(material, source);
                _materials.Add(index, material);
                return material;
            }

            private Texture2D? TextureOf(MaterialChannel? channel, bool linear)
            {
                if (channel?.Texture is not { } texture)
                {
                    return null;
                }
                if (channel.Value.TextureCoordinate != 0)
                {
                    throw new InvalidDataException("The StellarWorks material profile requires TEXCOORD_0.");
                }
                if (_textures.TryGetValue((texture.LogicalIndex, linear), out var existing))
                {
                    return existing;
                }
                var image = texture.PrimaryImage?.Content ?? throw new InvalidDataException("The glTF texture has no image.");
                var unity = Own(ReadTexture(image.Content.ToArray(), texture.Name ?? "StellarWorks GLB texture", linear));
                var sampler = texture.Sampler;
                if (sampler != null)
                {
                    unity.wrapModeU = Wrap((int)sampler.WrapS);
                    unity.wrapModeV = Wrap((int)sampler.WrapT);
                    unity.filterMode = (int)sampler.MagFilter == 9728 ? FilterMode.Point :
                        (int)sampler.MinFilter == 9987 ? FilterMode.Trilinear : FilterMode.Bilinear;
                }
                _textures.Add((texture.LogicalIndex, linear), unity);
                return unity;
            }

            private Texture2D Repack(Texture2D source, string name, Func<Color32, Color32> transform)
            {
                var pixels = source.GetPixels32();
                for (var i = 0; i < pixels.Length; i++)
                {
                    pixels[i] = transform(pixels[i]);
                }
                var texture = Own(new Texture2D(source.width, source.height, TextureFormat.RGBA32, true, true)
                {
                    name = name,
                    filterMode = source.filterMode,
                    wrapModeU = source.wrapModeU,
                    wrapModeV = source.wrapModeV
                });
                texture.SetPixels32(pixels);
                texture.Apply(updateMipmaps: true, makeNoLongerReadable: true);
                return texture;
            }

            private static byte Channel(float value) => (byte)Mathf.Clamp(Mathf.RoundToInt(value), 0, 255);

            private static TextureWrapMode Wrap(int mode) => mode switch
            {
                33071 => TextureWrapMode.Clamp,
                33648 => TextureWrapMode.Mirror,
                _ => TextureWrapMode.Repeat
            };

            private static Color Color(System.Numerics.Vector4 color) => new(color.X, color.Y, color.Z, color.W);

            private static void ApplyAlpha(Material material, GltfMaterial? source)
            {
                if (source?.Alpha == AlphaMode.MASK)
                {
                    material.SetFloat("_AlphaClip", 1);
                    material.SetFloat("_Cutoff", source.AlphaCutoff);
                    material.EnableKeyword("_ALPHATEST_ON");
                    material.SetOverrideTag("RenderType", "TransparentCutout");
                    material.renderQueue = (int)RenderQueue.AlphaTest;
                }
                else if (source?.Alpha == AlphaMode.BLEND)
                {
                    material.SetFloat("_Surface", 1);
                    material.SetFloat("_ZWrite", 0);
                    material.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
                    material.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
                    material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                    material.SetOverrideTag("RenderType", "Transparent");
                    material.SetShaderPassEnabled("ShadowCaster", false);
                    material.renderQueue = (int)RenderQueue.Transparent;
                }
            }

            public void Dispose()
            {
                foreach (var resource in _objects)
                {
                    Object.Destroy(resource);
                }
                _objects.Clear();
            }
        }

        internal static Texture2D ReadTexture(byte[] bytes, string name, bool linear)
        {
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, mipChain: true, linear: linear) { name = name };
            try
            {
                if (!ImageConversion.LoadImage(texture, bytes, markNonReadable: false) || texture.width > 8192 || texture.height > 8192)
                {
                    throw new InvalidDataException($"'{name}' is not a supported PNG/JPEG texture of at most 8192 pixels per axis.");
                }
                return texture;
            }
            catch
            {
                Object.Destroy(texture);
                throw;
            }
        }
    }
}
