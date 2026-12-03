using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace JannahGarden.EditorTools
{
    /// <summary>
    /// Import pipeline for everything under .../JannahGarden/ArabianHouse/ :
    ///  - textures: normal map / linear AO flags, 2048 max, ASTC on Android + iOS
    ///  - model: real (weighted) normals + Blender tangents, no animation/cameras/lights, scale 1
    ///  - UCX_* meshes become BoxColliders (convex MeshCollider for the stair ramp); their renderers are removed
    ///  - LODGroup: LOD0 = exterior + interior + door leaves, LOD1, LOD2, then culled
    ///  - SM_Door_* get the ArabianDoor component, swinging into the house
    ///  - materials M_ArabianHouse / M_ArabianHouseInterior are created in Materials/ (URP Simple Lit or
    ///    Built-in Standard, whichever pipeline the project uses) and remapped onto the model
    ///  - royal update (2026-11-24): T_*_Specular maps (R = highlight, A = smoothness) are plugged into the
    ///    house materials' empty specular slot (OmniShade or Simple Lit); SM_ArabianHouse_Lattice gets
    ///    M_ArabianHouseLattice = gold net, tiling T_ArabianHouseLattice_BaseColor, alpha cutout, double-sided
    /// </summary>
    public class ArabianHouseImporter : AssetPostprocessor
    {
        // The package was authored for Assets/JannahGarden/ArabianHouse/, but in this project it lives under
        // Assets/3D Assets/ArabianHouse/ArabianHouse/. Match on the asset folder itself so the pipeline runs
        // wherever the folder is moved to (it never ran before, so UCX_ collider boxes were being rendered).
        const string Marker = "/ArabianHouse/";
        const float Smoothness = 0.15f;   // Blender roughness 0.85

        // screen-relative height at which each LOD stops being used (mobile-friendly)
        const float Lod0Until = 0.30f, Lod1Until = 0.12f, Lod2Until = 0.02f;

        static readonly (string mat, string tex)[] Materials =
        {
            ("M_ArabianHouse", "T_ArabianHouse"),
            ("M_ArabianHouseInterior", "T_ArabianHouseInterior"),
            ("M_ArabianHouseLattice", "T_ArabianHouseLattice"),   // royal update: see-through gold nets
            ("M_ArabianHouseGold", "T_ArabianHouse"),             // gold faces: same atlas, MatCap metal
            ("M_ArabianHouseInteriorGold", "T_ArabianHouseInterior"),
        };
        const string LatticeMat = "M_ArabianHouseLattice";
        const float LatticeCutoff = 0.5f;
        // OmniShade highlight on the baked specular map (R = strength, A = smoothness)
        const float SpecBrightness = 1.3f, SpecSmoothness = 60f;
        // gold look (OmniShade): chrome MatCap multiplied over the gold albedo + hot specular + warm rim
        const string MatCapGold = "T_ArabianHouse_MatCapGold.png";
        const float GoldMatCapBrightness = 1.9f, GoldSpecBrightness = 3f, GoldSpecSmoothness = 90f;
        static readonly Color GoldRim = new Color(1f, 0.82f, 0.45f, 1f);
        // one-time "royal look" tune of the hand-made OmniShade house materials (marker in importer userData)
        const string RoyalMarker = "JG_RoyalLook_v1";
        const string MarbleMarker = "JG_Marble_v1";
        const float RoyalBrightness = 1.12f, RoyalAmbient = 0.85f, RoyalSaturation = 1.12f;
        static bool IsGold(string matName) => matName.EndsWith("Gold");

        static bool Ours(string path)
        {
            path = path.Replace('\\', '/');
            if (!path.Contains(Marker)) return false;
            string file = Path.GetFileName(path);
            return file.StartsWith("SM_ArabianHouse") || file.StartsWith("T_ArabianHouse");
        }

        public override uint GetVersion() => 3;

        // ------------------------------------------------------------------ textures
        void OnPreprocessTexture()
        {
            if (!Ours(assetPath)) return;
            var ti = (TextureImporter)assetImporter;
            string n = Path.GetFileNameWithoutExtension(assetPath);
            bool normal = n.EndsWith("_Normal");
            bool spec = n.EndsWith("_Specular");                 // R = highlight strength, A = smoothness
            bool lattice = n.StartsWith("T_ArabianHouseLattice") // small tiling net, alpha = bars
                        || n.EndsWith("MarbleDetail");             // tiling vein texture, alpha = vein strength
            ti.textureType = normal ? TextureImporterType.NormalMap : TextureImporterType.Default;
            ti.sRGBTexture = !(normal || spec || n.EndsWith("_AO"));
            ti.alphaSource = (spec || lattice) ? TextureImporterAlphaSource.FromInput : TextureImporterAlphaSource.None;
            ti.alphaIsTransparency = lattice;
            ti.mipmapEnabled = true;
            ti.mipMapsPreserveCoverage = lattice;                // nets don't fade away in the distance
            ti.alphaTestReferenceValue = LatticeCutoff;
            ti.wrapMode = lattice ? TextureWrapMode.Repeat : TextureWrapMode.Clamp;   // atlases clamp, net tiles
            ti.anisoLevel = lattice ? 4 : 2;
            int size = n.EndsWith("MarbleDetail") ? 1024 : lattice ? 256 : 2048;
            if (n.EndsWith("MarbleDetail")) { ti.alphaIsTransparency = false; ti.mipMapsPreserveCoverage = false; }
            ti.maxTextureSize = size;
            ti.textureCompression = TextureImporterCompression.Compressed;
            ti.userData = TexStamp;              // lets EnsureOnLoad find textures imported by an older script
            foreach (var platform in new[] { "Android", "iPhone" })
            {
                var s = ti.GetPlatformTextureSettings(platform);
                s.overridden = true;
                s.maxTextureSize = size;
                s.format = n.EndsWith("MarbleDetail") ? TextureImporterFormat.ASTC_5x5
                         : lattice ? TextureImporterFormat.ASTC_4x4
                         : normal ? TextureImporterFormat.ASTC_5x5 : TextureImporterFormat.ASTC_6x6;
                ti.SetPlatformTextureSettings(s);
            }
        }

        // ------------------------------------------------------------------ model
        void OnPreprocessModel()
        {
            if (!Ours(assetPath)) return;
            var mi = (ModelImporter)assetImporter;
            mi.globalScale = 1f;
            mi.useFileScale = true;
            mi.bakeAxisConversion = false;
            mi.importNormals = ModelImporterNormals.Import;      // keep the weighted normals from Blender
            mi.importTangents = ModelImporterTangents.Import;    // tangents match the baked normal map
            mi.importBlendShapes = false;
            mi.importVisibility = false;
            mi.importCameras = false;
            mi.importLights = false;
            mi.animationType = ModelImporterAnimationType.None;
            mi.importAnimation = false;
            mi.meshCompression = ModelImporterMeshCompression.Off;   // compression wobbles atlas UVs
            mi.isReadable = false;
            mi.optimizeMeshPolygons = true;
            mi.optimizeMeshVertices = true;
            mi.addCollider = false;
            mi.generateSecondaryUV = false;                      // UV0 is a non-overlapping atlas already
            mi.materialImportMode = ModelImporterMaterialImportMode.ImportStandard;
            mi.materialLocation = ModelImporterMaterialLocation.InPrefab;
        }

        readonly Dictionary<string, float> _openAngles = new Dictionary<string, float>();

        void OnPostprocessGameObjectWithUserProperties(GameObject go, string[] names, object[] values)
        {
            if (!Ours(assetPath)) return;
            for (int i = 0; i < names.Length; i++)
                if (names[i] == "open_angle_deg")
                {
                    try { _openAngles[go.name] = System.Convert.ToSingle(values[i]); }
                    catch { /* keep default */ }
                }
        }

        void OnPostprocessModel(GameObject root)
        {
            if (!Ours(assetPath)) return;
            var all = root.GetComponentsInChildren<Transform>(true);

            // -- collision
            foreach (var t in all.Where(x => x.name.StartsWith("UCX_")))
            {
                var mf = t.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null) continue;
                var mesh = mf.sharedMesh;
                if (IsAxisAlignedBox(mesh))
                {
                    var bc = t.gameObject.AddComponent<BoxCollider>();
                    bc.center = mesh.bounds.center;
                    bc.size = mesh.bounds.size;
                }
                else
                {
                    var mc = t.gameObject.AddComponent<MeshCollider>();
                    mc.sharedMesh = mesh;
                    mc.convex = true;
                }
                var mr = t.GetComponent<MeshRenderer>();
                if (mr) Object.DestroyImmediate(mr);
                Object.DestroyImmediate(mf);
            }

            // -- doors
            var doorRenderers = new List<Renderer>();
            foreach (var t in all.Where(x => x.name.StartsWith("SM_Door_")))
            {
                var door = t.gameObject.AddComponent<JannahGarden.ArabianDoor>();
                float a = Mathf.Abs(_openAngles.TryGetValue(t.name, out var v) ? v : 90f);
                var mf = t.GetComponent<MeshFilter>();
                Vector3 c = mf && mf.sharedMesh ? mf.sharedMesh.bounds.center : Vector3.zero;
                // pick the swing direction that moves the leaf towards the house centre (= inward)
                Vector3 local = t.localRotation * c;
                float Dist(float ang)
                {
                    Vector3 p = Quaternion.AngleAxis(ang, Vector3.up) * local + t.localPosition;
                    return new Vector2(p.x, p.z).magnitude;
                }
                door.openAngle = Dist(a) < Dist(-a) ? a : -a;
                var rb = t.gameObject.AddComponent<Rigidbody>();    // moving colliders want a kinematic body
                rb.isKinematic = true;
                rb.useGravity = false;
                var r = t.GetComponent<Renderer>();
                if (r) doorRenderers.Add(r);
            }

            // -- static flags for the non-moving parts
            var flags = StaticEditorFlags.BatchingStatic | StaticEditorFlags.OccluderStatic |
                        StaticEditorFlags.OccludeeStatic | StaticEditorFlags.ReflectionProbeStatic;
            foreach (var t in all)
            {
                bool moving = t.GetComponentInParent<JannahGarden.ArabianDoor>() != null;
                if (!moving) GameObjectUtility.SetStaticEditorFlags(t.gameObject, flags);
            }

            // -- LOD group
            Renderer R(string n) => all.FirstOrDefault(x => x.name == n)?.GetComponent<Renderer>();
            var lod0 = new[] { R("SM_ArabianHouse_LOD0"), R("SM_ArabianHouse_Interior"), R("SM_ArabianHouse_Lattice") }
                .Concat(doorRenderers).Where(r => r != null).ToArray();
            var lod1 = R("SM_ArabianHouse_LOD1");
            var lod2 = R("SM_ArabianHouse_LOD2");
            if (lod0.Length > 0 && lod1 && lod2)
            {
                var group = root.GetComponent<LODGroup>();      // Unity may already add one for *_LODn names
                if (group == null) group = root.AddComponent<LODGroup>();
                group.fadeMode = LODFadeMode.None;
                group.SetLODs(new[]
                {
                    new LOD(Lod0Until, lod0),
                    new LOD(Lod1Until, new[] { lod1 }),
                    new LOD(Lod2Until, new[] { lod2 }),
                });
                group.RecalculateBounds();
            }
        }

        static bool IsAxisAlignedBox(Mesh mesh)
        {
            // a wedge (the stair ramp) also has every vertex on the bounds extremes, so require a box's 12 triangles
            if (mesh.triangles.Length != 36) return false;
            var b = mesh.bounds;
            const float eps = 1e-3f;
            bool On(float v, float lo, float hi) => Mathf.Abs(v - lo) < eps || Mathf.Abs(v - hi) < eps;
            foreach (var p in mesh.vertices)
                if (!On(p.x, b.min.x, b.max.x) || !On(p.y, b.min.y, b.max.y) || !On(p.z, b.min.z, b.max.z))
                    return false;
            return true;
        }

        // ------------------------------------------------------------------ materials
        static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
        {
            foreach (var p in imported)
            {
                if (!Ours(p) || !p.EndsWith(".fbx", System.StringComparison.OrdinalIgnoreCase)) continue;
                string path = p;
                EditorApplication.delayCall += () => SetupMaterials(path, false);
            }
        }

        // When the FBX and this script change in the same refresh, Unity may import the model with the OLD script
        // and new material slots stay on Unity's default material. So after every script reload (and after leaving
        // play mode) re-check: SetupMaterials(rebuild:false) only adds what is missing and never touches hand edits.
        [InitializeOnLoadMethod]
        static void EnsureOnLoad()
        {
            EditorApplication.playModeStateChanged += s => { if (s == PlayModeStateChange.EnteredEditMode) QueueEnsure(); };
            QueueEnsure();
        }

        static void QueueEnsure()
        {
            EditorApplication.delayCall += () =>
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling) return;
                SetupAll(false);
            };
        }

        // Bump when OnPreprocessTexture rules change: textures stamped with an older value are re-imported once.
        const string TexStamp = "JG_TexRules_v4";

        static void ReimportStaleTextures()
        {
            foreach (var guid in AssetDatabase.FindAssets("T_ArabianHouse t:Texture2D"))
            {
                string p = AssetDatabase.GUIDToAssetPath(guid);
                if (!Ours(p)) continue;
                var ti = AssetImporter.GetAtPath(p) as TextureImporter;
                if (ti != null && ti.userData != TexStamp)
                    AssetDatabase.ImportAsset(p, ImportAssetOptions.ForceUpdate);   // re-runs OnPreprocessTexture
            }
        }

        static void SetupAll(bool rebuild)
        {
            ReimportStaleTextures();
            foreach (var guid in AssetDatabase.FindAssets("SM_ArabianHouse t:Model"))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (Ours(path)) SetupMaterials(path, rebuild);
            }
        }

        [MenuItem("Tools/Jannah Garden/Set Up Arabian House Materials (keep my edits)")]
        static void SetupMenu() => SetupAll(false);

        [MenuItem("Tools/Jannah Garden/Rebuild Arabian House Materials")]
        static void RebuildMenu()
        {
            foreach (var guid in AssetDatabase.FindAssets("SM_ArabianHouse t:Model"))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (Ours(path)) SetupMaterials(path, true);
            }
        }

        static void SetupMaterials(string fbxPath, bool rebuild)
        {
            var mi = AssetImporter.GetAtPath(fbxPath) as ModelImporter;
            if (mi == null) return;
            string baseDir = Path.GetDirectoryName(Path.GetDirectoryName(fbxPath)).Replace('\\', '/');
            string texDir = baseDir + "/Textures";
            string matDir = baseDir + "/Materials";
            var map = mi.GetExternalObjectMap();
            bool remapped = false;
            // base (non-gold) material per atlas = template for the gold / lattice clones (keeps the OmniShade look)
            var bases = new Dictionary<string, Material>();
            foreach (var (matName, texPrefix) in Materials)
            {
                bool lattice = matName == LatticeMat, gold = IsGold(matName);
                var id = new AssetImporter.SourceAssetIdentifier(typeof(Material), matName);
                // keep a hand-assigned material (e.g. the OmniShade ones in Textures/) unless rebuilding;
                // only fill in what is still missing (specular map, gold MatCap) + the one-time royal tune
                if (!rebuild && map.TryGetValue(id, out var existing) && existing is Material keep)
                {
                    if (lattice || gold) ApplyGoldLook(keep, texDir);
                    else
                    {
                        ApplySpecular(keep, texDir, texPrefix);
                        ApplyRoyalLook(keep);
                        ApplyMarbleLook(keep, texDir, texPrefix == "T_ArabianHouse");
                        bases[texPrefix] = keep;
                    }
                    continue;
                }
                if (!AssetDatabase.IsValidFolder(matDir)) AssetDatabase.CreateFolder(baseDir, "Materials");
                string matPath = $"{matDir}/{matName}.mat";
                var mat = AssetDatabase.LoadAssetAtPath<Material>(matPath);
                bases.TryGetValue(gold ? texPrefix : "T_ArabianHouse", out var template);
                if (mat == null)
                {
                    mat = lattice ? BuildLattice(null, texDir, template)
                        : gold ? BuildGold(null, texDir, texPrefix, template)
                        : BuildMaterial(null, texDir, texPrefix);
                    if (mat == null) continue;
                    mat.name = matName;
                    AssetDatabase.CreateAsset(mat, matPath);
                }
                else if (rebuild)
                {
                    if (lattice) BuildLattice(mat, texDir, template);
                    else if (gold) BuildGold(mat, texDir, texPrefix, template);
                    else BuildMaterial(mat, texDir, texPrefix);
                    EditorUtility.SetDirty(mat);
                }
                if (lattice || gold) ApplyGoldLook(mat, texDir);
                else
                {
                    ApplySpecular(mat, texDir, texPrefix);
                    ApplyRoyalLook(mat);
                    ApplyMarbleLook(mat, texDir, texPrefix == "T_ArabianHouse");
                    bases[texPrefix] = mat;
                }
                if (!map.TryGetValue(id, out var current) || current != mat)
                {
                    mi.AddRemap(id, mat);
                    remapped = true;
                }
            }
            AssetDatabase.SaveAssets();
            if (remapped) mi.SaveAndReimport();
        }

        /// <summary>Gold slot: clone of the atlas' base material (same texture), turned into polished metal.</summary>
        static Material BuildGold(Material mat, string texDir, string prefix, Material template)
        {
            if (mat == null)
            {
                if (IsOmniShade(template)) mat = new Material(template);
                else
                {
                    mat = BuildMaterial(null, texDir, prefix);          // URP / Standard fallback
                    if (mat == null) return null;
                    if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", 0.8f);
                    if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness", 0.8f);
                    if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", 1f);
                }
            }
            ApplySpecular(mat, texDir, prefix);
            return mat;
        }

        /// <summary>OmniShade gold: chrome MatCap (Multiply) over the gold albedo, hot specular, warm rim.
        /// Idempotent: only acts while the MatCap slot is empty.</summary>
        static void ApplyGoldLook(Material m, string texDir)
        {
            if (!IsOmniShade(m) || m.GetTexture("_MatCapTex") != null) return;
            var matcap = AssetDatabase.LoadAssetAtPath<Texture2D>($"{texDir}/{MatCapGold}");
            if (matcap == null) return;
            m.SetTexture("_MatCapTex", matcap); m.EnableKeyword("MATCAP");
            m.SetFloat("_MatCapBlend", 0f);
            m.EnableKeyword("_MATCAPBLEND_MULTIPLY"); m.DisableKeyword("_MATCAPBLEND_MULTIPLY_LIGHTEN");
            m.SetFloat("_MatCapBrightness", GoldMatCapBrightness);
            m.SetColor("_MatCapColor", Color.white);
            m.SetFloat("_MatCapStatic", 0f); m.DisableKeyword("MATCAP_STATIC");
            m.SetFloat("_MatCapPerspective", 1f); m.EnableKeyword("MATCAP_PERSPECTIVE");
            m.SetFloat("_Specular", 1f); m.EnableKeyword("SPECULAR");
            m.SetFloat("_SpecularBrightness", GoldSpecBrightness);
            m.SetFloat("_SpecularSmoothness", GoldSpecSmoothness);
            m.SetFloat("_Rim", 1f); m.EnableKeyword("RIM");
            m.SetColor("_RimColor", GoldRim);
            m.SetFloat("_RimAmount", 0.6f); m.SetFloat("_RimContrast", 4f);
            m.SetFloat("_RimBlend", 1f);
            foreach (var k in new[] { "_RIMBLEND_ALPHA_BLEND", "_RIMBLEND_MULTIPLY", "_RIMBLEND_MULTIPLY_LIGHTEN", "_RIMBLEND_TRANSPARENCY" })
                m.DisableKeyword(k);
            m.EnableKeyword("_RIMBLEND_ADDITIVE");
            m.SetFloat("_Saturation", 1f); m.DisableKeyword("BASE_SATURATION");   // 1.15 pushed shaded gold to orange
            if (m.HasProperty("_CutoutCutoff")) m.SetFloat("_CutoutCutoff", LatticeCutoff);
            EditorUtility.SetDirty(m);
        }

        /// <summary>One-time tune of the white/ivory house material: the old values (Brightness 1.32) were set
        /// for the brown plaster house and flatten white marble. Runs once per material (importer userData marker).</summary>
        static void ApplyRoyalLook(Material m)
        {
            if (!IsOmniShade(m)) return;
            var imp = AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(m));
            if (imp == null || (imp.userData ?? "").Contains(RoyalMarker)) return;
            Debug.Log($"[JannahGarden] Royal look on '{m.name}': Brightness {m.GetFloat("_Brightness")} -> {RoyalBrightness}, " +
                      $"Ambient {m.GetFloat("_AmbientBrightness")} -> {RoyalAmbient}, Saturation {m.GetFloat("_Saturation")} -> {RoyalSaturation}, Contrast -> 1.1");
            m.SetFloat("_Brightness", RoyalBrightness);
            m.SetFloat("_AmbientBrightness", RoyalAmbient); m.EnableKeyword("AMBIENT");
            m.SetFloat("_Saturation", RoyalSaturation); m.EnableKeyword("BASE_SATURATION");
            m.SetFloat("_Contrast", 1.1f); m.EnableKeyword("BASE_CONTRAST");
            EditorUtility.SetDirty(m);
            AssetDatabase.SaveAssetIfDirty(m);
            imp.userData = ((imp.userData ?? "") + " " + RoyalMarker).Trim();
            imp.SaveAndReimport();
        }

        /// <summary>White marble (one-time, marker JG_Marble_v1): crisp tiling veins via the OmniShade detail map
        /// (Alpha Blend on UV2 = the FBX 'MarbleUV' box projection, masked by the 'MarbleMask' vertex alpha so only
        /// marble faces get veins), a soft polish MatCap, and - outside - whiter shade (less blue sky ambient,
        /// more wrap-around sun, no saturation boost).</summary>
        static void ApplyMarbleLook(Material m, string texDir, bool exterior)
        {
            if (!IsOmniShade(m)) return;
            var imp = AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(m));
            if (imp == null || (imp.userData ?? "").Contains(MarbleMarker)) return;
            var veins = AssetDatabase.LoadAssetAtPath<Texture2D>($"{texDir}/T_ArabianHouse_MarbleDetail.png");
            var polish = AssetDatabase.LoadAssetAtPath<Texture2D>($"{texDir}/T_ArabianHouse_MatCapPolish.png");
            if (veins == null || polish == null) return;               // textures not imported yet -> next pass

            m.SetTexture("_DetailTex", veins); m.EnableKeyword("DETAIL");
            m.SetTextureScale("_DetailTex", Vector2.one); m.SetTextureOffset("_DetailTex", Vector2.zero);
            m.SetColor("_DetailColor", Color.white);
            m.SetFloat("_DetailBrightness", 1f); m.SetFloat("_DetailContrast", 1f); m.DisableKeyword("DETAIL_CONTRAST");
            m.SetFloat("_DetailBlend", 0f);                              // Alpha Blend
            foreach (var k in new[] { "_DETAILBLEND_ADDITIVE", "_DETAILBLEND_MULTIPLY", "_DETAILBLEND_MULTIPLY_LIGHTEN" })
                m.DisableKeyword(k);
            m.EnableKeyword("_DETAILBLEND_ALPHA_BLEND");
            m.SetFloat("_DetailUV", 1f); m.DisableKeyword("_DETAILUV_UV1"); m.EnableKeyword("_DETAILUV_UV2");
            m.SetFloat("_DetailVertexColors", 1f); m.EnableKeyword("DETAIL_VERTEX_COLORS");
            m.SetFloat("_DetailLighting", 0f); m.DisableKeyword("DETAIL_LIGHTING");

            m.SetTexture("_MatCapTex", polish); m.EnableKeyword("MATCAP");
            m.SetFloat("_MatCapBlend", 1f);
            m.DisableKeyword("_MATCAPBLEND_MULTIPLY"); m.EnableKeyword("_MATCAPBLEND_MULTIPLY_LIGHTEN");
            m.SetFloat("_MatCapBrightness", exterior ? 0.3f : 0.22f);
            m.SetColor("_MatCapColor", Color.white);
            m.SetFloat("_MatCapPerspective", 1f); m.EnableKeyword("MATCAP_PERSPECTIVE");

            if (exterior)
            {
                Debug.Log($"[JannahGarden] Marble look on '{m.name}': DiffuseWrap {m.GetFloat("_DiffuseWrap")} -> 0.35, " +
                          $"Ambient {m.GetFloat("_AmbientBrightness")} -> 0.6, Saturation {m.GetFloat("_Saturation")} -> 1, " +
                          $"Contrast {m.GetFloat("_Contrast")} -> 1, Brightness {m.GetFloat("_Brightness")} -> 1.15");
                m.SetFloat("_DiffuseWrap", 0.35f);
                m.SetFloat("_AmbientBrightness", 0.6f); m.EnableKeyword("AMBIENT");
                m.SetFloat("_Saturation", 1f); m.DisableKeyword("BASE_SATURATION");
                m.SetFloat("_Contrast", 1f); m.DisableKeyword("BASE_CONTRAST");
                m.SetFloat("_Brightness", 1.15f);
                m.SetColor("_Color", new Color(1f, 0.99f, 0.97f, 1f));
            }
            EditorUtility.SetDirty(m);
            AssetDatabase.SaveAssetIfDirty(m);
            imp.userData = ((imp.userData ?? "") + " " + MarbleMarker).Trim();
            imp.SaveAndReimport();
        }

        static bool IsOmniShade(Material m) => m != null && m.shader != null && m.shader.name.Contains("OmniShade");

        /// <summary>Baked specular map (R = highlight strength: gold 1, polished marble ~0.4; A = smoothness).</summary>
        static void ApplySpecular(Material m, string texDir, string prefix)
        {
            var spec = AssetDatabase.LoadAssetAtPath<Texture2D>($"{texDir}/{prefix}_Specular.png");
            if (spec == null || m == null) return;
            if (m.HasProperty("_SpecularTex") && IsOmniShade(m))
            {
                if (m.GetTexture("_SpecularTex") != null) return;          // already set up by hand
                m.SetTexture("_SpecularTex", spec);
                m.SetFloat("_Specular", 1f);
                m.EnableKeyword("SPECULAR");
                m.EnableKeyword("SPECULAR_MAP");
                m.SetFloat("_SpecularBrightness", SpecBrightness);
                m.SetFloat("_SpecularSmoothness", SpecSmoothness);
            }
            else if (m.HasProperty("_SpecGlossMap"))                       // URP Simple Lit
            {
                if (m.GetTexture("_SpecGlossMap") != null) return;
                m.SetTexture("_SpecGlossMap", spec);
                if (m.HasProperty("_SpecColor")) m.SetColor("_SpecColor", Color.white);
                if (m.HasProperty("_SpecularHighlights")) m.SetFloat("_SpecularHighlights", 1f);
                if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", 0.8f);
                m.EnableKeyword("_SPECGLOSSMAP");
            }
            else return;
            EditorUtility.SetDirty(m);
        }

        /// <summary>Gold net: tiling texture, alpha cutout, double-sided (single planes seen from both sides).</summary>
        static Material BuildLattice(Material mat, string texDir, Material template)
        {
            var tex = AssetDatabase.LoadAssetAtPath<Texture2D>($"{texDir}/T_ArabianHouseLattice_BaseColor.png");
            if (mat == null)
            {
                if (IsOmniShade(template)) mat = new Material(template);  // same lighting/colour grading as the house
                else
                {
                    Shader shader = GraphicsSettings.currentRenderPipeline != null
                        ? Shader.Find("Universal Render Pipeline/Lit") : Shader.Find("Standard");
                    if (shader == null) return null;
                    mat = new Material(shader);
                }
            }
            if (IsOmniShade(mat))
            {
                mat.SetTexture("_MainTex", tex);
                mat.SetTextureScale("_MainTex", Vector2.one); mat.SetTextureOffset("_MainTex", Vector2.zero);
                if (mat.HasProperty("_NormalTex")) mat.SetTexture("_NormalTex", null);
                mat.DisableKeyword("NORMAL_MAP");
                if (mat.HasProperty("_IgnoreMainTexAlpha")) mat.SetFloat("_IgnoreMainTexAlpha", 0f);
                mat.SetFloat("_Cutout", 1f); mat.EnableKeyword("CUTOUT");
                mat.SetFloat("_CutoutCutoff", LatticeCutoff);              // OmniShade's cutoff property
                mat.SetFloat("_Cull", (float)CullMode.Off);
                if (mat.HasProperty("_SpecularTex")) mat.SetTexture("_SpecularTex", null);
                mat.DisableKeyword("SPECULAR_MAP");
                mat.SetFloat("_Specular", 1f); mat.EnableKeyword("SPECULAR");
                mat.SetFloat("_SpecularBrightness", SpecBrightness);
                mat.SetFloat("_SpecularSmoothness", SpecSmoothness);
            }
            else if (mat.HasProperty("_BaseMap"))                          // URP Lit
            {
                mat.SetTexture("_BaseMap", tex);
                mat.SetColor("_BaseColor", Color.white);
                mat.SetFloat("_AlphaClip", 1f); mat.EnableKeyword("_ALPHATEST_ON");
                mat.SetFloat("_Cutoff", LatticeCutoff);
                mat.SetFloat("_Cull", (float)CullMode.Off);
                mat.SetFloat("_Metallic", 1f); mat.SetFloat("_Smoothness", 0.75f);
                mat.SetOverrideTag("RenderType", "TransparentCutout");
            }
            else                                                           // Built-in Standard
            {
                mat.SetTexture("_MainTex", tex);
                mat.SetFloat("_Mode", 1f); mat.EnableKeyword("_ALPHATEST_ON");
                mat.SetFloat("_Cutoff", LatticeCutoff);
                mat.SetFloat("_Metallic", 1f); mat.SetFloat("_Glossiness", 0.75f);
                mat.SetOverrideTag("RenderType", "TransparentCutout");
            }
            mat.renderQueue = (int)RenderQueue.AlphaTest;
            mat.enableInstancing = true;
            return mat;
        }

        static Material BuildMaterial(Material mat, string texDir, string prefix)
        {
            var albedo = AssetDatabase.LoadAssetAtPath<Texture2D>($"{texDir}/{prefix}_BaseColorAO.png");
            var normal = AssetDatabase.LoadAssetAtPath<Texture2D>($"{texDir}/{prefix}_Normal.png");

            Shader shader = null;
            var pipeline = GraphicsSettings.currentRenderPipeline;
            if (pipeline != null)
            {
                shader = Shader.Find("Universal Render Pipeline/Simple Lit");
                if (shader == null) shader = Shader.Find("Universal Render Pipeline/Lit");
                if (shader == null)
                    Debug.LogWarning($"[JannahGarden] Render pipeline '{pipeline.name}' is not URP; falling back to Standard.");
            }
            if (shader == null) shader = Shader.Find("Standard");
            if (shader == null)
            {
                Debug.LogError("[JannahGarden] No suitable shader found for the Arabian house materials.");
                return null;
            }

            if (mat == null) mat = new Material(shader);
            else mat.shader = shader;

            foreach (var prop in new[] { "_BaseMap", "_MainTex" })
                if (mat.HasProperty(prop)) mat.SetTexture(prop, albedo);
            foreach (var prop in new[] { "_BaseColor", "_Color" })
                if (mat.HasProperty(prop)) mat.SetColor(prop, Color.white);
            if (mat.HasProperty("_BumpMap"))
            {
                mat.SetTexture("_BumpMap", normal);
                mat.EnableKeyword("_NORMALMAP");
            }
            foreach (var prop in new[] { "_Smoothness", "_Glossiness" })
                if (mat.HasProperty(prop)) mat.SetFloat(prop, Smoothness);
            if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", 0f);
            mat.enableInstancing = true;
            return mat;
        }
    }
}
