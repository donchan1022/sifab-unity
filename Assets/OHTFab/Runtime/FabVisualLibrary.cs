using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace OHTFab
{
    // The simulator supplies footprints and poses. These reusable meshes are visual
    // representations of equipment families, authored inside the existing proxy bounds.
    internal sealed class FabVisualLibrary
    {
        internal readonly struct MeshPair
        {
            public readonly Mesh Overview;
            public readonly Mesh Detail;

            public MeshPair(Mesh overview, Mesh detail)
            {
                Overview = overview;
                Detail = detail;
            }
        }

        internal static readonly Color32 Panel = Finish(220, 232, 235, 0);
        internal static readonly Color32 Shell = Finish(183, 205, 213, 0);
        internal static readonly Color32 Metal = Finish(125, 154, 169, 80);
        internal static readonly Color32 Dark = Finish(47, 66, 79, 80);
        internal static readonly Color32 Recess = Finish(28, 45, 57, 0);
        internal static readonly Color32 Glass = Finish(37, 83, 105, 144);
        internal static readonly Color32 Teal = Finish(33, 128, 150, 80);
        internal static readonly Color32 Light = Finish(109, 224, 233, 208);
        internal static readonly Color32 Signal = Finish(103, 204, 201, 255);
        internal static readonly Color32 Safety = Finish(217, 158, 65, 0);

        private enum Family { Process, Lithography, Wet, Thermal, Metrology, Stocker, Interface }

        private readonly Dictionary<Family, MeshPair> equipment = new Dictionary<Family, MeshPair>();
        private readonly List<Mesh> owned;

        internal FabVisualLibrary(List<Mesh> owned)
        {
            this.owned = owned;
        }

        internal MeshPair ForEquipment(FabEquipment asset)
        {
            Family family = FamilyFor(asset);
            if (equipment.TryGetValue(family, out var pair)) return pair;

            pair = new MeshPair(BuildTool(family, false), BuildTool(family, true));
            equipment.Add(family, pair);
            return pair;
        }

        internal MeshPair ForVehicle(bool carrying) =>
            new MeshPair(BuildVehicle(carrying, false), BuildVehicle(carrying, true));

        private static Family FamilyFor(FabEquipment asset)
        {
            if (asset.kind == "stocker") return Family.Stocker;
            if (asset.kind == "entry" || asset.kind == "exit") return Family.Interface;

            return asset.area switch
            {
                "Litho" => Family.Lithography,
                "Wet_Etch" or "Planar" => Family.Wet,
                "Diffusion" => Family.Thermal,
                "Litho_Met" or "TF_Met" or "Def_Met" => Family.Metrology,
                _ => Family.Process
            };
        }

        private Mesh BuildTool(Family family, bool detail)
        {
            var mesh = new FabMeshBuilder();
            mesh.Box(0f, -.452f, 0f, .96f, .096f, .97f, Dark, .45f);

            switch (family)
            {
                case Family.Lithography:
                    Lithography(mesh, detail);
                    break;
                case Family.Wet:
                    WetBench(mesh, detail);
                    break;
                case Family.Thermal:
                    Thermal(mesh, detail);
                    break;
                case Family.Metrology:
                    Metrology(mesh, detail);
                    break;
                case Family.Stocker:
                    Stocker(mesh, detail);
                    break;
                case Family.Interface:
                    InterfaceStation(mesh, detail);
                    break;
                default:
                    ProcessTool(mesh, detail);
                    break;
            }

            return Own(mesh, family + (detail ? " detail" : " overview"));
        }

        private static void ProcessTool(FabMeshBuilder m, bool detail)
        {
            Body(m, detail, 0f, -.04f, .052f, .92f, .73f, .82f, Panel);
            Body(m, detail, -.08f, .355f, .09f, .76f, .17f, .70f, Shell);
            m.Box(.346f, .08f, -.29f, .13f, .49f, .13f, Teal, .72f);
            LoadPort(m, detail, -.11f, -.345f);
            m.Box(.345f, .41f, -.18f, .065f, .06f, .075f, Signal, .65f);
            if (!detail) return;

            m.Box(-.462f, -.07f, .12f, .012f, .51f, .55f, Metal, .48f);
            m.Box(-.469f, -.07f, .12f, .009f, .39f, .43f, Shell, .5f);
            m.Box(-.475f, .08f, -.034f, .012f, .036f, .10f, Dark, .35f);
            Vents(m, -.471f, .18f, .245f);
            m.Box(.194f, .24f, -.369f, .19f, .145f, .02f, Glass, .78f);
            m.Box(.191f, .218f, -.383f, .13f, .014f, .01f, Light, .38f);
            m.Box(-.08f, .446f, .07f, .51f, .014f, .41f, Metal, .52f);
            m.Box(.294f, -.198f, .466f, .18f, .31f, .013f, Dark, .48f);
        }

        private static void Lithography(FabMeshBuilder m, bool detail)
        {
            Body(m, detail, -.024f, -.045f, .075f, .91f, .73f, .76f, Panel);
            Body(m, detail, .045f, .324f, .14f, .79f, .235f, .59f, Shell);
            m.Box(0f, .205f, -.308f, .84f, .10f, .019f, Glass, .82f);
            m.Box(.402f, .235f, .09f, .048f, .055f, .76f, Teal, .74f);
            LoadPort(m, detail, -.12f, -.321f);
            m.Box(.38f, .441f, .07f, .070f, .045f, .095f, Signal, .65f);
            if (!detail) return;

            m.Box(.124f, -.13f, -.321f, .26f, .32f, .017f, Metal, .55f);
            m.Box(.124f, -.04f, -.335f, .214f, .105f, .013f, Glass, .68f);
            m.Box(.105f, -.05f, -.345f, .13f, .013f, .009f, Light, .40f);
            m.Box(-.483f, .087f, .048f, .015f, .29f, .59f, Shell, .60f);
            Vents(m, -.488f, -.10f, .23f);
            m.Box(-.03f, .445f, .13f, .47f, .015f, .33f, Metal, .56f);
        }

        private static void WetBench(FabMeshBuilder m, bool detail)
        {
            Body(m, detail, 0f, -.15f, .026f, .93f, .50f, .91f, Panel);
            m.Box(0f, .104f, .02f, .95f, .064f, .91f, Metal, .66f);
            for (int i = 0; i < 2; i++)
            {
                float z = i == 0 ? -.20f : .23f;
                Body(m, detail, 0f, .254f, z, .79f, .25f, .37f, i == 0 ? Glass : Shell);
                m.Box(0f, .388f, z, .74f, .036f, .32f, Teal, .72f);
                if (!detail) continue;
                m.Box(-.394f, .241f, z, .031f, .21f, .38f, Panel, .72f);
                m.Box(.394f, .241f, z, .031f, .21f, .38f, Panel, .72f);
                m.Box(-.27f, .408f, z, .11f, .022f, .19f, Dark, .45f);
            }
            m.Box(.344f, .443f, .229f, .065f, .064f, .082f, Signal, .7f);
            if (detail)
            {
                m.Box(.471f, -.10f, -.06f, .013f, .25f, .53f, Metal, .47f);
                m.Box(-.27f, -.147f, -.436f, .27f, .245f, .014f, Shell, .52f);
                m.Box(.25f, -.058f, -.436f, .23f, .102f, .015f, Glass, .68f);
            }
        }

        private static void Thermal(FabMeshBuilder m, bool detail)
        {
            Body(m, detail, 0f, -.17f, .018f, .94f, .48f, .89f, Shell);
            Body(m, detail, .025f, .10f, .15f, .86f, .23f, .65f, Panel);
            for (int i = 0; i < 2; i++)
            {
                float z = i == 0 ? -.025f : .292f;
                m.Cylinder(.017f, .298f, z, .238f, .123f, .235f, detail ? 12 : 6, Metal, .65f);
                m.Cylinder(.017f, .411f, z, .166f, .093f, .052f, detail ? 12 : 6, Panel, .64f);
                if (detail)
                    m.Cylinder(.017f, .225f, z, .252f, .136f, .036f, 12, Dark, .50f);
            }
            LoadPort(m, detail, -.07f, -.412f);
            m.Box(.37f, .442f, .28f, .066f, .075f, .080f, Signal, .72f);
            if (detail)
            {
                Vents(m, -.474f, -.014f, .165f);
                m.Box(.23f, .04f, -.433f, .19f, .10f, .015f, Glass, .68f);
            }
        }

        private static void Metrology(FabMeshBuilder m, bool detail)
        {
            Body(m, detail, -.02f, -.165f, .025f, .92f, .46f, .88f, Panel);
            Body(m, detail, -.065f, .147f, .11f, .76f, .34f, .61f, Glass);
            Body(m, detail, -.067f, .347f, .12f, .81f, .104f, .66f, Panel);
            m.Box(.363f, .127f, .16f, .084f, .34f, .44f, Metal, .52f);
            LoadPort(m, detail, -.08f, -.39f);
            m.Box(.307f, .423f, .15f, .081f, .054f, .105f, Signal, .69f);
            if (detail)
            {
                m.Box(-.437f, .14f, -.12f, .028f, .335f, .037f, Shell, .60f);
                m.Box(-.437f, .14f, .347f, .028f, .335f, .037f, Shell, .60f);
                m.Box(-.029f, -.04f, -.425f, .30f, .096f, .017f, Metal, .57f);
                m.Box(.255f, -.042f, -.425f, .13f, .075f, .017f, Glass, .53f);
            }
        }

        private static void Stocker(FabMeshBuilder m, bool detail)
        {
            Body(m, detail, 0f, .001f, .074f, .88f, .88f, .72f, Recess);
            m.Box(-.420f, .003f, -.02f, .091f, .88f, .77f, Panel, .80f);
            m.Box(.420f, .003f, -.02f, .091f, .88f, .77f, Panel, .80f);
            Body(m, detail, 0f, .437f, .015f, .93f, .097f, .88f, Shell);
            int shelfCount = detail ? 5 : 3;
            for (int i = 0; i < shelfCount; i++)
            {
                float y = Mathf.Lerp(-.29f, .32f, i / (shelfCount - 1f));
                m.Box(0f, y, -.328f, .75f, .025f, .19f, Metal, .66f);
                if (detail)
                    m.Box(0f, y + .003f, -.426f, .63f, .01f, .008f, Teal, .33f);
            }
            m.Box(.399f, .482f, -.224f, .078f, .03f, .075f, Signal, .70f);
            if (detail)
                m.Box(-.465f, .079f, .114f, .014f, .48f, .41f, Shell, .54f);
        }

        private static void InterfaceStation(FabMeshBuilder m, bool detail)
        {
            Body(m, detail, 0f, -.237f, .03f, .9f, .33f, .87f, Panel);
            m.Box(-.34f, .162f, .05f, .16f, .49f, .59f, Shell, .73f);
            m.Box(.34f, .162f, .05f, .16f, .49f, .59f, Shell, .73f);
            m.Box(0f, .391f, .06f, .84f, .13f, .61f, Metal, .73f);
            m.Box(0f, -.058f, -.019f, .50f, .045f, .53f, Dark, .67f);
            m.Box(.337f, .475f, .05f, .082f, .033f, .10f, Signal, .65f);
            if (detail)
            {
                m.Box(0f, .405f, -.256f, .44f, .025f, .026f, Light, .54f);
                m.Box(-.235f, -.029f, -.03f, .022f, .021f, .47f, Safety, .50f);
                m.Box(.235f, -.029f, -.03f, .022f, .021f, .47f, Safety, .50f);
            }
        }

        private static void LoadPort(FabMeshBuilder m, bool detail, float x, float front)
        {
            float depth = Mathf.Min(1f, (front + .495f) / .169f);
            m.Box(x, -.137f, front - .039f * depth, .37f, .285f, .087f * depth, Dark, .79f);
            m.Box(x, -.254f, front - .105f * depth, .38f, .04f, .128f * depth, Metal, .72f);
            if (!detail) return;

            m.Box(x, -.131f, front - .085f * depth, .265f, .17f, .016f * depth, Recess, .62f);
            m.Box(x, -.049f, front - .098f * depth, .253f, .020f, .019f * depth, Teal, .56f);
            m.Box(x - .140f, -.142f, front - .097f * depth, .017f, .162f, .019f * depth, Shell, .54f);
            m.Box(x + .140f, -.142f, front - .097f * depth, .017f, .162f, .019f * depth, Shell, .54f);
        }

        private static void Vents(FabMeshBuilder m, float x, float top, float z)
        {
            for (int row = 0; row < 5; row++)
                m.Box(x, top - row * .039f, z, .008f, .014f, .224f, Recess, .20f);
        }

        private Mesh BuildVehicle(bool carrying, bool detail)
        {
            var m = new FabMeshBuilder();
            Body(m, detail, 0f, .075f, 0f, .86f, .32f, .82f, Panel);
            m.Box(0f, .255f, 0f, .71f, .075f, .77f, Dark, .68f);
            m.Box(0f, .324f, -.295f, .54f, .125f, .19f, Metal, .63f);
            m.Box(0f, .324f, .295f, .54f, .125f, .19f, Metal, .63f);
            m.Box(0f, -.116f, 0f, .52f, .071f, .47f, Recess, .66f);
            m.Box(0f, .244f, .021f, .54f, .055f, .19f, Signal, .83f);

            m.Box(0f, .093f, .425f, .61f, .073f, .028f, Signal, .83f);
            m.Box(0f, .093f, -.425f, .61f, .073f, .028f, Signal, .75f);
            if (detail)
            {
                m.Box(-.437f, .068f, .016f, .023f, .125f, .55f, Dark, .63f);
                m.Box(.437f, .068f, .016f, .023f, .125f, .55f, Dark, .63f);
                m.Box(-.452f, .1f, .013f, .011f, .029f, .42f, Signal, .70f);
                m.Box(.452f, .1f, .013f, .011f, .029f, .42f, Signal, .70f);
                m.Box(0f, -.174f, 0f, .315f, .055f, .325f, Metal, .56f);
                m.Box(-.27f, .391f, .283f, .062f, .041f, .118f, Dark, .45f);
                m.Box(.27f, .391f, .283f, .062f, .041f, .118f, Dark, .45f);
                m.Box(-.27f, .391f, -.283f, .062f, .041f, .118f, Dark, .45f);
                m.Box(.27f, .391f, -.283f, .062f, .041f, .118f, Dark, .45f);
            }
            if (carrying)
            {
                Body(m, detail, 0f, -.341f, .004f, .635f, .262f, .525f, Safety);
                m.Box(0f, -.468f, .003f, .65f, .046f, .53f, Metal, .65f);
                m.Box(0f, -.324f, .276f, .482f, .161f, .035f, Dark, .64f);
                if (detail)
                    m.Box(0f, -.32f, .296f, .391f, .095f, .014f, Shell, .48f);
            }

            return Own(m, (carrying ? "OHT carrying FOUP" : "OHT empty") + (detail ? " detail" : " overview"));
        }

        private static void Body(FabMeshBuilder mesh, bool detail, float x, float y, float z,
                                 float width, float height, float depth, Color32 finish)
        {
            var center = new Vector3(x, y, z);
            var size = new Vector3(width, height, depth);
            if (detail) mesh.BevelBox(center, size, .036f, finish);
            else mesh.Box(center, size, finish, .78f);
        }

        private Mesh Own(FabMeshBuilder builder, string name)
        {
            Mesh mesh = builder.ToMesh(name);
            owned.Add(mesh);
            return mesh;
        }

        private static Color32 Finish(byte r, byte g, byte b, byte surface)
        {
            // Vertex attributes are read directly in the linear render pipeline.
            Color32 linear = ((Color)new Color32(r, g, b, 255)).linear;
            linear.a = surface;
            return linear;
        }
    }

    internal sealed class FabMeshBuilder
    {
        private readonly List<Vector3> vertices = new List<Vector3>();
        private readonly List<Vector3> normals = new List<Vector3>();
        private readonly List<Color32> colors = new List<Color32>();
        private readonly List<Vector2> faceUv = new List<Vector2>();
        private readonly List<Vector2> lineStyle = new List<Vector2>();
        private readonly List<int> triangles = new List<int>();

        public void Box(float x, float y, float z, float width, float height, float depth, Color32 finish, float wire)
        {
            Box(new Vector3(x, y, z), new Vector3(width, height, depth), finish, wire);
        }

        public void Box(Vector3 center, Vector3 size, Color32 finish, float wire, Quaternion? yaw = null, bool rail = false)
        {
            Quaternion rotation = yaw ?? Quaternion.identity;
            Vector3 x = rotation * Vector3.right * (size.x * .5f);
            Vector3 y = rotation * Vector3.up * (size.y * .5f);
            Vector3 z = rotation * Vector3.forward * (size.z * .5f);
            Face(center + z, x, y, finish, rail ? 0f : wire, 0f);
            Face(center - z, -x, y, finish, rail ? 0f : wire, 0f);
            Face(center + x, -z, y, finish, wire, rail ? 2f : 0f);
            Face(center - x, z, y, finish, wire, rail ? 2f : 0f);
            Face(center + y, x, -z, finish, wire, rail ? 1f : 0f);
            Face(center - y, x, z, finish, wire, rail ? 1f : 0f);
        }

        public void BevelBox(Vector3 center, Vector3 size, float bevel, Color32 finish)
        {
            Vector3 half = size * .5f;
            float rim = Mathf.Min(bevel, Mathf.Min(half.x, Mathf.Min(half.y, half.z)) * .44f);
            var bottom = Octagon(center, half.x - rim, half.z - rim, -half.y, rim * .60f);
            var lower = Octagon(center, half.x, half.z, -half.y + rim, rim * 1.6f);
            var upper = Octagon(center, half.x, half.z, half.y - rim, rim * 1.6f);
            var top = Octagon(center, half.x - rim, half.z - rim, half.y, rim * .60f);
            Band(bottom, lower, finish, .27f);
            Band(lower, upper, finish, .62f);
            Band(upper, top, finish, .32f);
            Cap(bottom, center - Vector3.up * half.y, half.x, half.z, finish, false);
            Cap(top, center + Vector3.up * half.y, half.x, half.z, finish, true);
        }

        public void Cylinder(float x, float y, float z, float radiusX, float radiusZ, float height,
                             int sides, Color32 finish, float wire)
        {
            Vector3 center = new Vector3(x, y, z);
            var lower = new Vector3[sides];
            var upper = new Vector3[sides];
            for (int i = 0; i < sides; i++)
            {
                float angle = i * Mathf.PI * 2f / sides;
                Vector3 point = center + new Vector3(radiusX * Mathf.Cos(angle), -height * .5f, radiusZ * Mathf.Sin(angle));
                lower[i] = point;
                upper[i] = point + Vector3.up * height;
            }
            Band(lower, upper, finish, wire, 1f);
            Cap(lower, center - Vector3.up * (height * .5f), radiusX, radiusZ, finish, false);
            Cap(upper, center + Vector3.up * (height * .5f), radiusX, radiusZ, finish, true);
        }

        private static Vector3[] Octagon(Vector3 center, float x, float z, float y, float cut)
        {
            return new[]
            {
                center + new Vector3(-x + cut, y, -z), center + new Vector3(x - cut, y, -z),
                center + new Vector3(x, y, -z + cut), center + new Vector3(x, y, z - cut),
                center + new Vector3(x - cut, y, z), center + new Vector3(-x + cut, y, z),
                center + new Vector3(-x, y, z - cut), center + new Vector3(-x, y, -z + cut)
            };
        }

        private void Face(Vector3 center, Vector3 u, Vector3 v, Color32 finish, float wire, float direction)
        {
            Quad(center - u - v, center + u - v, center + u + v, center - u + v, finish, wire, direction);
        }

        private void Band(Vector3[] lower, Vector3[] upper, Color32 finish, float wire, float direction = 0f)
        {
            for (int i = 0; i < lower.Length; i++)
            {
                int next = (i + 1) % lower.Length;
                Quad(lower[i], upper[i], upper[next], lower[next], finish, wire, direction);
            }
        }

        private void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Color32 finish, float wire, float direction)
        {
            int start = vertices.Count;
            Vector3 normal = Vector3.Cross(b - a, c - a).normalized;
            Vector2 style = new Vector2(wire, direction);
            Add(a, normal, Vector2.zero, style, finish);
            Add(b, normal, Vector2.right, style, finish);
            Add(c, normal, Vector2.one, style, finish);
            Add(d, normal, Vector2.up, style, finish);
            triangles.Add(start);
            triangles.Add(start + 1);
            triangles.Add(start + 2);
            triangles.Add(start);
            triangles.Add(start + 2);
            triangles.Add(start + 3);
        }

        private void Cap(Vector3[] ring, Vector3 center, float halfX, float halfZ, Color32 finish, bool top)
        {
            int start = vertices.Count;
            Vector3 normal = top ? Vector3.up : Vector3.down;
            Vector2 style = new Vector2(.32f, 0f);
            Add(center, normal, new Vector2(.5f, .5f), style, finish);
            for (int i = 0; i < ring.Length; i++)
            {
                Vector3 d = ring[i] - center;
                Add(ring[i], normal, new Vector2(.5f + d.x / (2f * halfX), .5f + d.z / (2f * halfZ)), style, finish);
                int current = start + 1 + i;
                int next = start + 1 + (i + 1) % ring.Length;
                triangles.Add(start);
                triangles.Add(top ? next : current);
                triangles.Add(top ? current : next);
            }
        }

        private void Add(Vector3 vertex, Vector3 normal, Vector2 uv, Vector2 style, Color32 finish)
        {
            vertices.Add(vertex);
            normals.Add(normal);
            faceUv.Add(uv);
            lineStyle.Add(style);
            colors.Add(finish);
        }

        public Mesh ToMesh(string name)
        {
            var mesh = new Mesh { name = name, indexFormat = vertices.Count > ushort.MaxValue ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetColors(colors);
            mesh.SetUVs(0, faceUv);
            mesh.SetUVs(1, lineStyle);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateBounds();
            mesh.UploadMeshData(true);
            return mesh;
        }
    }
}
