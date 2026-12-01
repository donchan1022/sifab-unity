using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace OHTFab
{
    public sealed class FabSelectable : MonoBehaviour
    {
        public string id;
        public bool vehicle;
        public int index;
        public string area;
        public string bay;
        public string group;
        public string kind;
        public Renderer visual;
        public float approximateHeight;

        private MeshFilter meshFilter;
        private FabVisualLibrary.MeshPair emptyMeshes, loadedMeshes;
        private bool detailed, carrying;

        internal Mesh DetailedMesh => emptyMeshes.Detail;

        internal void SetMeshes(MeshFilter filter, FabVisualLibrary.MeshPair empty, FabVisualLibrary.MeshPair loaded = default)
        {
            meshFilter = filter;
            emptyMeshes = empty;
            loadedMeshes = loaded;
            ApplyMesh();
        }

        internal void UseDetail(bool value)
        {
            if (detailed == value) return;
            detailed = value;
            ApplyMesh();
        }

        internal void UpdateDetail(float distanceSquared, float nearDistanceSquared)
        {
            UseDetail(distanceSquared < nearDistanceSquared * (detailed ? 1.36f : 1f));
        }

        internal void SetCarrying(bool value)
        {
            if (carrying == value) return;
            carrying = value;
            ApplyMesh();
        }

        private void ApplyMesh()
        {
            var pair = carrying ? loadedMeshes : emptyMeshes;
            meshFilter.sharedMesh = detailed ? pair.Detail : pair.Overview;
        }
    }

    public sealed class FabSceneBuilder
    {
        public sealed class SceneResult
        {
            public Transform root;
            public FabSelectable[] equipment;
            public FabSelectable[] vehicles;
            public Renderer[] railRenderers;
            public Renderer floorRenderer;
            public Material material;
            public Texture2D contactShadows;
            public readonly List<Mesh> ownedMeshes = new List<Mesh>();
            public float waveRadius;
            public float fabWaveRadius;
            public float overviewDistance;
        }

        private readonly FabLayout layout;
        private readonly Shader shader;
        internal static readonly Vector3 VehicleSize = new Vector3(1.6f, .75f, 2.25f);
        private enum CleanroomSurface { Floor = 1, Equipment, Rail, Vehicle, Architecture }

        public FabSceneBuilder(FabLayout layout, Shader shader)
        {
            this.layout = layout;
            this.shader = shader;
        }

        public SceneResult Build()
        {
            var shared = new Material(shader) { name = "OHT: shared hologram material" };
            var root = new GameObject("FAB: simulator topology (generated)").transform;
            var result = new SceneResult
            {
                root = root,
                material = shared,
                equipment = new FabSelectable[layout.equipment.Length],
                vehicles = new FabSelectable[layout.vehicles.Length]
            };

            float minX = float.PositiveInfinity, maxX = float.NegativeInfinity;
            float minZ = float.PositiveInfinity, maxZ = float.NegativeInfinity;
            foreach (var node in layout.nodes)
            {
                minX = Math.Min(minX, node.x);
                maxX = Math.Max(maxX, node.x);
                minZ = Math.Min(minZ, node.z);
                maxZ = Math.Max(maxZ, node.z);
            }
            float width = Math.Max(30f, maxX - minX);
            float depth = Math.Max(30f, maxZ - minZ);
            result.overviewDistance = Mathf.Max(width, depth) * 1.07f;
            const float floorCoverage = 4f;
            float floorWidth = Mathf.Max(width + 14f, width * floorCoverage);
            float floorDepth = Mathf.Max(depth + 14f, depth * floorCoverage);
            float centerX = (minX + maxX) * .5f;
            float centerZ = (minZ + maxZ) * .5f;
            float waveMaxX = Mathf.Abs(centerX) + floorWidth * .5f;
            float waveMaxZ = Mathf.Abs(centerZ) + floorDepth * .5f;
            result.waveRadius = Mathf.Sqrt(waveMaxX * waveMaxX + waveMaxZ * waveMaxZ) + 8f;

            // The cutaway envelope sits outside all source rail chords and equipment footprints.
            foreach (var tool in layout.equipment)
            {
                minX = Math.Min(minX, tool.x - tool.w * .5f);
                maxX = Math.Max(maxX, tool.x + tool.w * .5f);
                minZ = Math.Min(minZ, tool.z - tool.d * .5f);
                maxZ = Math.Max(maxZ, tool.z + tool.d * .5f);
            }
            const float perimeterClearance = 5f;
            var envelope = new Vector4(minX - perimeterClearance, minZ - perimeterClearance,
                                       maxX + perimeterClearance, maxZ + perimeterClearance);
            float fabMaxX = Mathf.Max(Mathf.Abs(envelope.x), Mathf.Abs(envelope.z));
            float fabMaxZ = Mathf.Max(Mathf.Abs(envelope.y), Mathf.Abs(envelope.w));
            result.fabWaveRadius = Mathf.Min(result.waveRadius, Mathf.Sqrt(fabMaxX * fabMaxX + fabMaxZ * fabMaxZ) + 5f);

            var floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
            floor.name = "FAB FLOOR / visual envelope";
            floor.transform.SetParent(root, false);
            floor.transform.localPosition = new Vector3(centerX, -.17f, centerZ);
            floor.transform.localScale = new Vector3(floorWidth, .3f, floorDepth);
            UnityEngine.Object.Destroy(floor.GetComponent<Collider>());
            result.floorRenderer = floor.GetComponent<Renderer>();
            Assign(result.floorRenderer, shared, new Color(.62f, .68f, .72f), CleanroomSurface.Floor);
            AddPerimeter(envelope, result);
            result.railRenderers = new[] { AddRails(false, "INTRABAY RAILS", result), AddRails(true, "INTERBAY RAILS", result) };

            var models = new FabVisualLibrary(result.ownedMeshes);
            for (int i = 0; i < layout.equipment.Length; i++)
            {
                var asset = layout.equipment[i];
                var node = new GameObject(asset.id);
                node.transform.SetParent(root, false);
                node.transform.localPosition = new Vector3(asset.x, 0f, asset.z);
                var selector = node.AddComponent<FabSelectable>();
                selector.id = asset.id;
                selector.index = i;
                selector.kind = asset.kind;
                selector.area = asset.area;
                selector.bay = asset.bay;
                selector.group = asset.group;
                // Heights are the existing visual estimates. Source w/d are horizontal footprint dimensions.
                float height = asset.kind == "stocker" ? 5.1f : asset.kind == "entry" || asset.kind == "exit" ? 2.7f : 2.6f;
                selector.approximateHeight = height;
                var model = new GameObject("Equipment model");
                model.transform.SetParent(node.transform, false);
                model.transform.localPosition = Vector3.up * (height * .5f);
                model.transform.localScale = new Vector3(Mathf.Max(.5f, asset.w), height, Mathf.Max(.5f, asset.d));
                var filter = model.AddComponent<MeshFilter>();
                selector.visual = model.AddComponent<MeshRenderer>();
                selector.SetMeshes(filter, models.ForEquipment(asset));
                var hitbox = node.AddComponent<BoxCollider>();
                hitbox.center = Vector3.up * (height * .5f);
                hitbox.size = new Vector3(Mathf.Max(.6f, asset.w), height, Mathf.Max(.6f, asset.d));
                Assign(selector.visual, shared, Color.white, CleanroomSurface.Equipment);
                result.equipment[i] = selector;
            }

            var emptyOht = models.ForVehicle(false);
            var loadedOht = models.ForVehicle(true);
            for (int i = 0; i < layout.vehicles.Length; i++)
            {
                var vehicle = layout.vehicles[i];
                var node = new GameObject(vehicle.id);
                node.transform.SetParent(root, false);
                node.transform.localScale = VehicleSize;
                var selector = node.AddComponent<FabSelectable>();
                selector.vehicle = true;
                selector.id = vehicle.id;
                selector.index = i;
                selector.approximateHeight = .68f;
                var filter = node.AddComponent<MeshFilter>();
                selector.visual = node.AddComponent<MeshRenderer>();
                selector.SetMeshes(filter, emptyOht, loadedOht);
                node.AddComponent<BoxCollider>().size = new Vector3(1.3f, 1.8f, 1.3f);
                Assign(selector.visual, shared, new Color(.34f, .72f, .92f), CleanroomSurface.Vehicle);
                result.vehicles[i] = selector;
            }

            result.contactShadows = CreateContactShadows(result.equipment, envelope, out Vector4 contactBounds);
            var floorProps = new MaterialPropertyBlock();
            result.floorRenderer.GetPropertyBlock(floorProps);
            floorProps.SetTexture("_FabContactTexture", result.contactShadows);
            floorProps.SetVector("_FabContactBounds", contactBounds);
            floorProps.SetVector("_FabEnvelope", envelope);
            result.floorRenderer.SetPropertyBlock(floorProps);
            return result;
        }

        private static void Assign(Renderer renderer, Material material, Color color, CleanroomSurface surface)
        {
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            var block = new MaterialPropertyBlock();
            block.SetColor("_BaseColor", color);
            block.SetColor("_AlertColor", new Color(1f, .07f, .13f));
            block.SetFloat("_FabCleanroomSurface", (float)surface);
            if (surface == CleanroomSurface.Floor)
            {
                block.SetFloat("_HoloRole", 1f);
                block.SetFloat("_FloorGridDensity", .10f);
                block.SetFloat("_FloorBrightness", .11f);
            }
            else if (surface == CleanroomSurface.Architecture)
                block.SetFloat("_HoloRole", 2f);
            renderer.SetPropertyBlock(block);
        }

        private Texture2D CreateContactShadows(FabSelectable[] equipment, Vector4 envelope, out Vector4 bounds)
        {
            // One floor sample reads the equipment footprints and overhead rail shadows.
            const int width = 1024;
            const float feather = 1.25f;
            float worldWidth = envelope.z - envelope.x;
            float worldDepth = envelope.w - envelope.y;
            int height = Mathf.Max(1, Mathf.RoundToInt(width * worldDepth / worldWidth));
            float stepX = worldWidth / width;
            float stepZ = worldDepth / height;
            bounds = new Vector4(envelope.x, envelope.y, 1f / worldWidth, 1f / worldDepth);

            var pixels = new Color32[width * height];
            foreach (var asset in equipment)
            {
                Bounds body = asset.visual.bounds;
                int x0 = Mathf.Clamp(Mathf.FloorToInt((body.min.x - feather - envelope.x) / stepX), 0, width - 1);
                int x1 = Mathf.Clamp(Mathf.CeilToInt((body.max.x + feather - envelope.x) / stepX), 0, width - 1);
                int z0 = Mathf.Clamp(Mathf.FloorToInt((body.min.z - feather - envelope.y) / stepZ), 0, height - 1);
                int z1 = Mathf.Clamp(Mathf.CeilToInt((body.max.z + feather - envelope.y) / stepZ), 0, height - 1);
                for (int z = z0; z <= z1; z++)
                {
                    float dz = Mathf.Max(0f, Mathf.Abs(envelope.y + (z + .5f) * stepZ - body.center.z) - body.extents.z);
                    for (int x = x0; x <= x1; x++)
                    {
                        float dx = Mathf.Max(0f, Mathf.Abs(envelope.x + (x + .5f) * stepX - body.center.x) - body.extents.x);
                        float distance = Mathf.Sqrt(dx * dx + dz * dz);
                        byte value = (byte)Mathf.RoundToInt(255f * (1f - Mathf.SmoothStep(0f, 1f, distance / feather)));
                        int index = z * width + x;
                        if (value > pixels[index].r) pixels[index].r = value;
                    }
                }
            }

            const float railFeather = .86f;
            var shadowOffset = new Vector2(.72f, .57f);
            foreach (var rail in layout.rails)
            {
                var a = layout.nodes[rail.a];
                var b = layout.nodes[rail.b];
                Vector2 start = new Vector2(a.x, a.z) + shadowOffset;
                Vector2 end = new Vector2(b.x, b.z) + shadowOffset;
                Vector2 chord = end - start;
                float lengthSquared = chord.sqrMagnitude;
                if (lengthSquared < .0001f) continue;

                int x0 = Mathf.Clamp(Mathf.FloorToInt((Mathf.Min(start.x, end.x) - railFeather - envelope.x) / stepX), 0, width - 1);
                int x1 = Mathf.Clamp(Mathf.CeilToInt((Mathf.Max(start.x, end.x) + railFeather - envelope.x) / stepX), 0, width - 1);
                int z0 = Mathf.Clamp(Mathf.FloorToInt((Mathf.Min(start.y, end.y) - railFeather - envelope.y) / stepZ), 0, height - 1);
                int z1 = Mathf.Clamp(Mathf.CeilToInt((Mathf.Max(start.y, end.y) + railFeather - envelope.y) / stepZ), 0, height - 1);
                for (int z = z0; z <= z1; z++)
                {
                    float worldZ = envelope.y + (z + .5f) * stepZ;
                    for (int x = x0; x <= x1; x++)
                    {
                        Vector2 point = new Vector2(envelope.x + (x + .5f) * stepX, worldZ) - start;
                        float along = Mathf.Clamp01(Vector2.Dot(point, chord) / lengthSquared);
                        float distance = (point - chord * along).magnitude;
                        byte value = (byte)Mathf.RoundToInt(255f * (1f - Mathf.SmoothStep(0f, 1f, distance / railFeather)));
                        int index = z * width + x;
                        if (value > pixels[index].g) pixels[index].g = value;
                    }
                }
            }

            var texture = new Texture2D(width, height, TextureFormat.RGBA32, true, true)
            {
                name = "FAB cleanroom contact shadows",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Trilinear
            };
            texture.SetPixels32(pixels);
            texture.Apply(true, true);
            return texture;
        }


        private Renderer AddRails(bool interbay, string name, SceneResult result)
        {
            var mesh = new FabMeshBuilder();
            foreach (var rail in layout.rails)
            {
                if (rail.interbay != interbay) continue;
                var a = layout.nodes[rail.a];
                var b = layout.nodes[rail.b];
                var from = new Vector3(a.x, 6f, a.z);
                var to = new Vector3(b.x, 6f, b.z);
                Vector3 segment = to - from;
                float length = segment.magnitude;
                if (length < .0001f) continue;

                Vector3 center = (from + to) * .5f;
                Quaternion rotation = Quaternion.LookRotation(segment / length, Vector3.up);
                float width = interbay ? .39f : .30f;
                mesh.Box(center + Vector3.down * .04f, new Vector3(width, .16f, length),
                         FabVisualLibrary.Dark, .47f, rotation, true);
                mesh.Box(center + Vector3.up * .08f, new Vector3(width * .78f, .08f, length),
                         interbay ? FabVisualLibrary.Metal : FabVisualLibrary.Teal, .76f, rotation, true);
            }
            return AddCombinedMesh(result, mesh, name, CleanroomSurface.Rail);
        }

        private static void AddPerimeter(Vector4 outline, SceneResult result)
        {
            var mesh = new FabMeshBuilder();
            float left = outline.x, right = outline.z, front = outline.y, back = outline.w;
            float width = right - left, depth = back - front;
            float centerX = (left + right) * .5f, centerZ = (front + back) * .5f;
            mesh.Box(centerX, .10f, front, width + .6f, .24f, .56f, FabVisualLibrary.Dark, 0f);
            mesh.Box(centerX, .10f, back, width + .6f, .24f, .56f, FabVisualLibrary.Dark, 0f);
            mesh.Box(left, .10f, centerZ, .56f, .24f, depth, FabVisualLibrary.Dark, 0f);
            mesh.Box(right, .10f, centerZ, .56f, .24f, depth, FabVisualLibrary.Dark, 0f);

            int panels = Mathf.CeilToInt(width / 12f);
            float spacing = width / panels;
            for (int i = 0; i < panels; i++)
            {
                float x = left + (i + .5f) * spacing;
                mesh.Box(x, 1.66f, back, spacing - .13f, 2.95f, .45f, FabVisualLibrary.Panel, 0f);
                mesh.Box(x, .42f, back - .246f, spacing - .23f, .42f, .07f, FabVisualLibrary.Shell, 0f);
                mesh.Box(x, 2.68f, back - .247f, spacing - .55f, .48f, .066f, FabVisualLibrary.Glass, 0f);
                mesh.Box(x, 3.22f, back - .10f, spacing - .15f, .14f, .61f, FabVisualLibrary.Metal, 0f);
                mesh.Box(x, 3.15f, back - .355f, spacing * .61f, .046f, .15f, FabVisualLibrary.Light, 0f);
                if (i % 2 == 0)
                {
                    mesh.Box(x - spacing * .5f, 1.89f, back - .15f, .44f, 3.56f, .56f, FabVisualLibrary.Metal, 0f);
                    mesh.Box(x, .245f, front, spacing * .28f, .07f, .26f, FabVisualLibrary.Teal, 0f);
                }
            }

            int piers = Mathf.CeilToInt(depth / 19f);
            for (int i = 0; i < piers; i++)
            {
                float z = front + (i + .5f) * depth / piers;
                mesh.Box(left, 1.17f, z, .53f, 2.12f, .66f, FabVisualLibrary.Shell, 0f);
                mesh.Box(right, 1.17f, z, .53f, 2.12f, .66f, FabVisualLibrary.Shell, 0f);
                mesh.Box(left, 2.27f, z, .61f, .12f, .74f, FabVisualLibrary.Light, 0f);
                mesh.Box(right, 2.27f, z, .61f, .12f, .74f, FabVisualLibrary.Light, 0f);
            }

            AddCombinedMesh(result, mesh, "Cleanroom cutaway perimeter", CleanroomSurface.Architecture);
        }

        private static Renderer AddCombinedMesh(SceneResult result, FabMeshBuilder builder, string name, CleanroomSurface surface)
        {
            var node = new GameObject(name);
            node.transform.SetParent(result.root, false);
            Mesh mesh = builder.ToMesh(name);
            result.ownedMeshes.Add(mesh);
            node.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = node.AddComponent<MeshRenderer>();
            Assign(renderer, result.material, Color.white, surface);
            return renderer;
        }
    }
}
