using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Where every Garden Tile on the paved roads goes, baked by <c>Jannah/Roads/Build Road Tiles</c>
/// (Editor/GardenRoadTiler.cs) from the terrain's painted road layer.
///
/// <para>Stored as transforms, not as geometry. The roads cover about 4,300 m², which is thousands of
/// tiles; baked into meshes that would be hundreds of MB of player data. As matrices it is a few
/// hundred KB, and <see cref="RoadDecorationManager"/> draws them GPU-instanced — the full tile mesh
/// near the camera, a low-poly slab (<see cref="farMeshes"/>) beyond <see cref="lodDistance"/>.</para>
/// </summary>
[CreateAssetMenu(menuName = "Jannah/Road Tile Layout", fileName = "RoadTileLayout")]
public class RoadTileLayout : ScriptableObject
{
    [Tooltip("Full-detail tile meshes, indexed by RoadTileChunk.tileType.")]
    public Mesh[] nearMeshes;

    [Tooltip("Low-poly slabs with the same outline, same indexing. Drawn beyond lodDistance.")]
    public Mesh[] farMeshes;

    [Tooltip("Instancing-enabled stone material shared by every tile.")]
    public Material material;

    [Tooltip("Metres from the camera beyond which a chunk switches to the low-poly slabs.")]
    public float lodDistance = 28f;

    [Tooltip("Metres from the camera beyond which a chunk is not drawn at all.")]
    public float cullDistance = 160f;

    [Tooltip("Ground outline of each tile, same indexing as nearMeshes. Baked from the meshes; the " +
             "player's own paving snaps tiles against these outlines.")]
    public RoadTileFootprint[] footprints;

    [Tooltip("Display names of each tile, same indexing as nearMeshes.")]
    public string[] tileNames;

    [Tooltip("Tray icons for each tile, same indexing as nearMeshes. Baked from the meshes themselves " +
             "by Jannah/Roads/Bake Tile Icons, at neutral white so the UI can tint one sprite to any " +
             "swatch and show the player exactly the stone they are about to lay.")]
    public Sprite[] tileIcons;

    [Tooltip("What one tile of each type costs in Noor coins when the player lays it by hand, same " +
             "indexing as nearMeshes. A type priced 0 or missing falls back to defaultTileCost.")]
    public int[] tileCosts;

    [Tooltip("Price of a hand-laid tile whose type has no entry in tileCosts.")]
    public int defaultTileCost = 12;

    [Tooltip("Most tiles the player may lay by hand in total. Guards the instanced draw and the save " +
             "file from a garden paved stone by stone for a week.")]
    public int handTileLimit = 6000;

    public int CostOf(int tileType)
    {
        if (tileCosts != null && tileType >= 0 && tileType < tileCosts.Length && tileCosts[tileType] > 0)
            return tileCosts[tileType];
        return Mathf.Max(1, defaultTileCost);
    }

    public RoadTileFootprint FootprintOf(int tileType)
    {
        if (footprints == null || tileType < 0 || tileType >= footprints.Length) return null;
        RoadTileFootprint f = footprints[tileType];
        return f != null && f.IsValid ? f : null;
    }

    /// <summary>This tile's tray icon, or null if none is baked — the UI falls back to a text card.</summary>
    public Sprite IconOf(int tileType)
    {
        if (tileIcons == null || tileType < 0 || tileType >= tileIcons.Length) return null;
        return tileIcons[tileType];
    }

    public string NameOf(int tileType)
    {
        if (tileNames != null && tileType >= 0 && tileType < tileNames.Length && !string.IsNullOrEmpty(tileNames[tileType]))
            return tileNames[tileType];
        return "Tile " + tileType;
    }

    /// <summary>How many tile types this layout can lay — the shortest of the arrays that matter.</summary>
    public int TileTypeCount => nearMeshes != null ? nearMeshes.Length : 0;

    [Tooltip("Grout left between two tiles the player lays by hand, metres. Matches the baked roads.")]
    public float handGap = 0.05f;

    [Tooltip("How far a hand-laid tile sits above the terrain, metres. Matches the baked roads.")]
    public float handLift = 0.045f;

    public List<RoadTileSection> sections = new List<RoadTileSection>();

    public RoadTileSection Find(string id)
    {
        foreach (RoadTileSection s in sections)
            if (s != null && s.id == id) return s;
        return null;
    }
}

[Serializable]
public class RoadTileSection
{
    public string id;
    public string displayName;
    [Tooltip("Paving pattern, for reference only — the matrices already encode it.")]
    public string pattern;
    public Vector3 center;
    public int tileCount;
    public List<RoadTileChunk> chunks = new List<RoadTileChunk>();
}

/// <summary>One tile type within one patch of ground — one instanced draw.</summary>
[Serializable]
public class RoadTileChunk
{
    public int tileType;
    public Bounds bounds;
    public Matrix4x4[] matrices;
}

/// <summary>
/// One tile's footprint on the ground: the convex outline of its mesh seen from above, in the tile's
/// own local XZ, metres, wound counter-clockwise.
///
/// <para>The baked roads never needed this — their matrices already encode a finished pattern. The
/// player's own paving does: <see cref="RoadTileSnapper"/> fits a tile against its neighbours edge to
/// edge and corner to corner, which means knowing where a hexagon's six corners actually are rather
/// than approximating every tile with a box.</para>
/// </summary>
[Serializable]
public class RoadTileFootprint
{
    public Vector2[] points = Array.Empty<Vector2>();

    /// <summary>Distance from the tile's centre to its furthest corner — the broad-phase radius.</summary>
    public float radius;

    public bool IsValid => points != null && points.Length >= 3;
}
