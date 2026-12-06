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
