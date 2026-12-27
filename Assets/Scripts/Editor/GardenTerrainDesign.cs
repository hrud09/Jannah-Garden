using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// The garden's ground, as numbers instead of brush strokes: road curves, heights the land passes
/// through, hills and level pads. <see cref="GardenTerrainBuilder"/> turns it into the terrain.
///
/// <para>To move a road, move its points here and run Jannah/Environment/Terrain Redesign/Rebuild Garden
/// Terrain. All positions are world X/Z in metres.</para>
/// </summary>
public class GardenTerrainDesign : ScriptableObject
{
    public enum Surface { Earth, Stone }

    [Serializable]
    public class Road
    {
        public string name;
        public Surface surface;
        [Tooltip("Full width in metres.")] public float width = 3f;
        [Tooltip("Stone only: this road is the border between two unlockable areas. Earth roads always are.")]
        public bool dividesAreas;
        public Vector2[] points;
    }

    /// <summary>A height the land passes through (x, z, metres). The land between is a smooth blend.</summary>
    public List<Vector3> heights = new List<Vector3>();
    [Tooltip("How far each height reaches, metres.")] public float heightReach = 13f;

    /// <summary>x, z, metres above the land around it, radius.</summary>
    public List<Vector4> hills = new List<Vector4>();

    /// <summary>x, z, height, radius: dead level inside the radius.</summary>
    public List<Vector4> pads = new List<Vector4>();

    public List<Road> roads = new List<Road>();

    public float noiseHeight = 0.22f;
    public float rimHeight = 5.5f;

    public void SetDefaults()
    {
        heights = new List<Vector3>
        {
            // Public Space terrace: level with the foot of all four stairs
            V(120,137,5.33f), V(97,160,5.35f), V(143,160,5.35f), V(120,183,5.33f), V(103,143,5.5f), V(137,143,5.6f), V(103,174,5.5f), V(137,174,5.6f),
            // Around the lake
            V(99,138,5.6f), V(87,133,5.55f), V(78,132,5.9f), V(66,120,6f), V(63,104,5.9f), V(76,98,4.7f), V(122,127,6.7f), V(128,122,6.6f),
            V(133,111,6.4f), V(124,101,6f), V(112,92,5.7f), V(98,89,5.5f), V(88,93,5.1f),
            // West garden
            V(60,134,6.6f), V(42,147,7f), V(36,124,7f), V(52,106,7f), V(34,174,6.95f), V(54,163,6.3f), V(73,156,5.9f), V(27,144,7.5f),
            V(27,110,7.6f), V(36,86,7.4f), V(57,88,6.7f), V(86,166,5.7f),
            // East garden
            V(150,145,6.4f), V(172,145,7.5f), V(165,121,8.2f), V(150,120,7.2f), V(164,108,9.6f), V(174,100,9f), V(150,92,7.1f), V(172,72,7.5f), V(160,168,6.5f),
            // Jungle
            V(100,60,6.2f), V(67,48,6.4f), V(126,57,6.4f), V(100,42,6f), V(41,40,6.8f), V(98,30,6.2f), V(149,48,6.8f), V(170,30,7.4f), V(28,26,7.6f), V(70,70,6.3f), V(130,80,6.4f),
        };
        hills = new List<Vector4>
        {
            H(157,152,1.5f,9), H(145,133,1f,8), H(46,151,1.1f,8), H(36,100,1.3f,8), H(150,80,1.3f,10), H(112,74,1.2f,10), H(86,62,1.1f,9),
            H(52,140,0.8f,7), H(92,151,0.7f,8), H(55,71,1f,8), H(125,38,1.1f,8), H(70,36,1.1f,8),
        };
        pads = new List<Vector4>
        {
            H(164,108,10.08f,3.6f), H(52,106,7.14f,3.6f), H(34,174,6.94f,3.6f), // majlis tents
            H(86.3f,131f,5.55f,1.4f), H(121.4f,126.2f,6.72f,1.6f),             // lake stairs, land end
        };

        Vector2 j1 = P(68,171), j2 = P(37,160), j3 = P(73,156), j4 = P(43,134), j5 = P(78,132), j6 = P(27,134), j7 = P(34,114), j8 = P(54,120), j9 = P(63,104),
            j10 = P(112,133.5f), j11 = P(133,111), j12 = P(67,48), j13 = P(126,57), j14 = P(100,42), j15 = P(41,40), j16 = P(98,30), j17 = P(149,48), j18 = P(165,120);
        roads = new List<Road>
        {
            // Outer loop
            E("Outer north", 3, P(120,181.5f), P(116.6f,180.2f), P(115.4f,175.5f), P(111,172.8f), P(103,172.3f), P(86,172.3f), j1),
            E("Outer north-west", 3, j1, P(56,169), P(44,167), P(38,165), j2),
            E("Outer west", 3, j2, P(30,153), P(27,144), j6, P(28,124), j7),
            E("Outer south-west", 3, j7, P(28.5f,103), P(26.5f,90), P(26.5f,76), P(28,62), P(33,50), j15),
            E("Outer south", 3, j15, P(52,32), P(72,28), j16, P(115,28), P(130,31), P(141,37), j17),
            E("Outer south-east", 3, j17, P(161,60), P(168,76), P(173,92), P(173,106), j18),
            E("Outer north-east", 3, j18, P(171,134), P(171.5f,150), P(167,163), P(157,170.5f), P(143,172.5f), P(130,172.5f), P(124.8f,175.5f), P(123.6f,180), P(120,181.5f)),
            // Garden roads
            E("Public Space west", 3, j2, P(48,156.5f), P(60,155.5f), j3, P(85,159.5f), P(94,160), P(101.5f,160)),
            E("Blossom Rise", 3, j1, P(75,165), j3),
            E("Heart Garden", 3, j3, P(71.5f,145), P(72.5f,137), j5),
            E("Rose Terrace", 3, j3, P(63,147), P(52,138.5f), j4),
            E("Western Glade", 3, j6, j4), E("Emerald walk", 3, j4, P(48,127), j8, P(58.5f,112), j9),
            E("Edge Thicket", 3, j7, P(44,115), j8, P(66,125), j5),
            E("Jungle west", 3, j9, P(53,97), P(48,87), P(46,79), P(53,70), P(57,57), j12),
            E("Jungle east", 3, j11, P(129,98), P(128.5f,90), P(134.5f,78), P(131,65), j13),
            E("Jungle middle", 3, j13, P(113,49), j14, P(84,43), j12),
            E("Jungle south-west", 3, j12, P(53,41), j15), E("Jungle south", 3, j16, P(98.5f,36), j14), E("Jungle south-east", 3, j13, P(137,56), j17),
            E("Sunset Field", 3, j11, P(143,114.5f), P(153,121), j18),
            // Lake ring
            E("Lake ring north", 4, j5, P(87,137.5f), P(99,138), j10, P(125,127), P(131,119), j11),
            E("Lake ring west", 4, j5, P(68.5f,124), P(63.5f,114), j9),
            // Stone
            S("Lake crossing", 3.5f, false, j9, P(70,99), P(78,97.6f), P(88,92.5f), P(100,89.5f), P(113,93), P(124,101.5f), j11),
            S("Promenade", 5, true, P(119.8f,141.5f), P(119.6f,138.5f), P(117,135.5f), j10),
            S("Public Space east", 2.5f, false, P(138,160), P(145,160.5f), P(152,164.5f), P(157,170.5f)),
            S("West stairs landing", 2.6f, false, P(87.5f,137.5f), P(86.6f,133.5f), P(86.4f,130)),
            S("East stairs landing", 3, false, P(125.5f,126.6f), P(122.8f,127.4f), P(120.8f,125.4f)),
            // Majlis paths (they end inside an area, so they never divide one)
            E("Emerald majlis", 2, P(58.5f,112), P(55.8f,109.5f)),
            E("Saffron majlis", 2, P(173.4f,102), P(170,106), P(167.4f,108)),
            E("Indigo majlis", 2, P(40,166), P(37.2f,170.6f)),
        };
    }

    private static Vector3 V(float x, float z, float y) => new Vector3(x, z, y);
    private static Vector4 H(float x, float z, float y, float r) => new Vector4(x, z, y, r);
    private static Vector2 P(float x, float z) => new Vector2(x, z);
    private static Road E(string n, float w, params Vector2[] p) => new Road { name = n, width = w, points = p, dividesAreas = true };
    private static Road S(string n, float w, bool divides, params Vector2[] p) => new Road { name = n, width = w, points = p, surface = Surface.Stone, dividesAreas = divides };

    /// <summary>The road's centre line as points about a quarter of a metre apart (Catmull-Rom through its points).</summary>
    public static List<Vector2> Centreline(Road road)
    {
        var result = new List<Vector2>();
        Vector2[] p = road.points;
        for (int i = 0; i < p.Length - 1; i++)
        {
            Vector2 a = p[Mathf.Max(0, i - 1)], b = p[i], c = p[i + 1], d = p[Mathf.Min(p.Length - 1, i + 2)];
            int steps = Mathf.Max(2, Mathf.CeilToInt((c - b).magnitude / 0.25f));
            for (int k = 0; k < steps; k++)
            {
                float t = k / (float)steps;
                result.Add(0.5f * (2f * b + (c - a) * t + (2f * a - 5f * b + 4f * c - d) * t * t + (3f * b - a - 3f * c + d) * t * t * t));
            }
        }
        result.Add(p[p.Length - 1]);
        return result;
    }
}
