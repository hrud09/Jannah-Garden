// Horse setup for Unity.
// 1. Copy the whole "Horse" folder into your project's Assets folder.
// 2. Wait for the import, then run the menu:  Tools > Horse > Build Variant Prefabs
// It creates materials (Built-in, URP or HDRP, detected automatically), an Animator
// Controller with all clips, and one prefab per variant in Horse/Prefabs.

using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using UnityEngine.Rendering;

namespace HorseAsset.Editor
{
    // Import settings for the model and textures, applied automatically on import.
    public class HorseImportSettings : AssetPostprocessor
    {
        const string ModelFile = "Horse_Rigged.fbx";

        void OnPreprocessModel()
        {
            if (!assetPath.EndsWith(ModelFile)) return;
            var mi = (ModelImporter)assetImporter;
            mi.animationType = ModelImporterAnimationType.Generic;
            mi.importAnimation = true;
            mi.importBlendShapes = false;
        }

        void OnPreprocessAnimation()
        {
            if (!assetPath.EndsWith(ModelFile)) return;
            var mi = (ModelImporter)assetImporter;
            // only configure the clips once, so later edits made in the Inspector are kept
            if (mi.clipAnimations != null && mi.clipAnimations.Length > 0) return;
            var clips = mi.defaultClipAnimations;
            foreach (var c in clips)
            {
                c.name = HorseSetup.CleanClipName(c.takeName);
                c.loopTime = true;
            }
            mi.clipAnimations = clips;
        }

        void OnPreprocessTexture()
        {
            string p = assetPath.Replace('\\', '/');
            if (!p.Contains("/Textures/")) return;
            string file = Path.GetFileNameWithoutExtension(p);
            if (!file.StartsWith("T_Horse_Hair")) return;
            var ti = (TextureImporter)assetImporter;
            ti.alphaIsTransparency = true;
            ti.mipMapsPreserveCoverage = true;   // keeps thin hair strands visible at a distance
            ti.alphaTestReferenceValue = 0.35f;
        }
    }

    public static class HorseSetup
    {
        static readonly string[] Variants = { "Default", "Bay", "Black", "Palomino" };

        public static string CleanClipName(string take)
        {
            if (string.IsNullOrEmpty(take)) return take;
            int i = take.LastIndexOf('|');
            return i >= 0 ? take.Substring(i + 1) : take;
        }

        enum Pipeline { BuiltIn, URP, HDRP, Other }

        static Pipeline DetectPipeline(out Shader shader)
        {
            var rp = GraphicsSettings.currentRenderPipeline;
            if (rp == null)
            {
                shader = Shader.Find("Standard");
                return Pipeline.BuiltIn;
            }
            string n = rp.GetType().Name;
            if (n.Contains("Universal"))
            {
                shader = Shader.Find("Universal Render Pipeline/Lit");
                return Pipeline.URP;
            }
            if (n.Contains("HD"))
            {
                shader = Shader.Find("HDRP/Lit");
                return Pipeline.HDRP;
            }
            shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            return Pipeline.Other;
        }

        [MenuItem("Tools/Horse/Build Variant Prefabs")]
        public static void Build()
        {
            string guid = AssetDatabase.FindAssets("Horse_Rigged t:Model").FirstOrDefault();
            if (guid == null)
            {
                EditorUtility.DisplayDialog("Horse", "Horse_Rigged.fbx was not found in the project.", "OK");
                return;
            }
            string fbxPath = AssetDatabase.GUIDToAssetPath(guid);
            string root = Path.GetDirectoryName(Path.GetDirectoryName(fbxPath)).Replace('\\', '/');

            // make sure the import settings are applied (also when the folder was imported before this script)
            var mi = (ModelImporter)AssetImporter.GetAtPath(fbxPath);
            bool reimport = mi.animationType != ModelImporterAnimationType.Generic ||
                            mi.clipAnimations == null || mi.clipAnimations.Length == 0;
            if (reimport)
            {
                mi.animationType = ModelImporterAnimationType.Generic;
                var clips = mi.defaultClipAnimations;
                foreach (var c in clips) { c.name = CleanClipName(c.takeName); c.loopTime = true; }
                mi.clipAnimations = clips;
                mi.SaveAndReimport();
            }

            var model = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
            var animClips = AssetDatabase.LoadAllAssetsAtPath(fbxPath).OfType<AnimationClip>()
                .Where(c => !c.name.StartsWith("__preview__")).ToArray();

            EnsureFolder(root, "Materials");
            EnsureFolder(root, "Prefabs");
            EnsureFolder(root, "Animation");

            var controller = BuildController(root + "/Animation/Horse.controller", animClips);

            Shader shader;
            var pipeline = DetectPipeline(out shader);
            if (shader == null)
            {
                EditorUtility.DisplayDialog("Horse", "Could not find a Lit shader for the active render pipeline.", "OK");
                return;
            }

            var eyeTex = LoadTex(root, "Default", "T_EyeH");
            foreach (var v in Variants)
            {
                EnsureFolder(root + "/Materials", v);
                string suffix = v == "Default" ? "" : "_" + v;
                var body = MakeMat(root, v, "M_Body", shader, pipeline,
                    LoadTex(root, v, v == "Default" ? "T_Horse_Body White" : "T_Horse_Body" + suffix), 0.25f, false);
                var hair = MakeMat(root, v, "M_Hair", shader, pipeline,
                    LoadTex(root, v, "T_Horse_Hair" + suffix), 0.2f, true);
                var saddle = MakeMat(root, v, "M_Saddle1", shader, pipeline,
                    LoadTex(root, v, "T_Saddle" + suffix), 0.35f, false);
                var tack = MakeMat(root, v, "M_Saddle2", shader, pipeline,
                    LoadTex(root, v, "T_Saddle2" + suffix), 0.35f, false);
                var eye = MakeMat(root, v, "M_Eye", shader, pipeline, eyeTex, 0.85f, false);

                var inst = (GameObject)PrefabUtility.InstantiatePrefab(model);
                inst.name = "Horse_" + v;
                foreach (var smr in inst.GetComponentsInChildren<SkinnedMeshRenderer>())
                {
                    var mats = smr.sharedMaterials;
                    for (int i = 0; i < mats.Length; i++)
                    {
                        string n = mats[i] != null ? mats[i].name : "";
                        if (n.Contains("Saddle1")) mats[i] = saddle;
                        else if (n.Contains("Saddle2")) mats[i] = tack;
                        else if (n.Contains("Hair")) mats[i] = hair;
                        else if (n.Contains("Eye")) mats[i] = eye;
                        else if (n.Contains("Body")) mats[i] = body;
                    }
                    smr.sharedMaterials = mats;
                    smr.updateWhenOffscreen = false;
                }
                var animator = inst.GetComponent<Animator>();
                if (animator == null) animator = inst.AddComponent<Animator>();
                animator.runtimeAnimatorController = controller;
                animator.applyRootMotion = false;   // all clips are in place
                animator.cullingMode = AnimatorCullingMode.CullUpdateTransforms;

                PrefabUtility.SaveAsPrefabAsset(inst, root + "/Prefabs/Horse_" + v + ".prefab");
                Object.DestroyImmediate(inst);
            }
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log("[Horse] Built " + Variants.Length + " prefabs in " + root + "/Prefabs (" + pipeline +
                      ", " + animClips.Length + " clips: " + string.Join(", ", animClips.Select(c => c.name)) + ")");
        }

        static AnimatorController BuildController(string path, AnimationClip[] clips)
        {
            if (AssetDatabase.LoadAssetAtPath<AnimatorController>(path) != null)
                AssetDatabase.DeleteAsset(path);
            var ctrl = AnimatorController.CreateAnimatorControllerAtPath(path);
            var sm = ctrl.layers[0].stateMachine;
            AnimatorState idle = null;
            string[] order = { "Idle", "Walk", "Run", "Gallop", "GrassEating" };
            var sorted = clips.OrderBy(c => { int i = System.Array.IndexOf(order, c.name); return i < 0 ? 99 : i; });
            int row = 0;
            foreach (var clip in sorted)
            {
                var st = sm.AddState(clip.name, new Vector3(300, row * 60, 0));
                st.motion = clip;
                if (clip.name == "Idle") idle = st;
                row++;
            }
            if (idle != null) sm.defaultState = idle;
            return ctrl;
        }

        static Texture2D LoadTex(string root, string variant, string name)
        {
            var t = AssetDatabase.LoadAssetAtPath<Texture2D>(root + "/Textures/" + variant + "/" + name + ".png");
            if (t == null) Debug.LogWarning("[Horse] Missing texture " + variant + "/" + name + ".png");
            return t;
        }

        static void EnsureFolder(string parent, string name)
        {
            if (!AssetDatabase.IsValidFolder(parent + "/" + name))
                AssetDatabase.CreateFolder(parent, name);
        }

        static Material MakeMat(string root, string variant, string baseName, Shader shader, Pipeline p,
                                Texture2D tex, float smoothness, bool cutout)
        {
            string path = root + "/Materials/" + variant + "/" + baseName + "_" + variant + ".mat";
            var m = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (m == null)
            {
                m = new Material(shader);
                AssetDatabase.CreateAsset(m, path);
            }
            else m.shader = shader;

            if (tex != null)
            {
                foreach (var prop in new[] { "_BaseMap", "_BaseColorMap", "_MainTex" })
                    if (m.HasProperty(prop)) m.SetTexture(prop, tex);
            }
            foreach (var prop in new[] { "_BaseColor", "_Color" })
                if (m.HasProperty(prop)) m.SetColor(prop, Color.white);
            foreach (var prop in new[] { "_Smoothness", "_Glossiness" })
                if (m.HasProperty(prop)) m.SetFloat(prop, smoothness);
            if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", 0f);

            if (cutout)
            {
                switch (p)
                {
                    case Pipeline.URP:
                        m.SetFloat("_AlphaClip", 1f);
                        m.SetFloat("_Cutoff", 0.35f);
                        m.SetFloat("_Cull", (float)CullMode.Off);
                        m.EnableKeyword("_ALPHATEST_ON");
                        m.SetOverrideTag("RenderType", "TransparentCutout");
                        m.renderQueue = (int)RenderQueue.AlphaTest;
                        break;
                    case Pipeline.HDRP:
                        m.SetFloat("_AlphaCutoffEnable", 1f);
                        m.SetFloat("_AlphaCutoff", 0.35f);
                        m.SetFloat("_DoubleSidedEnable", 1f);
                        m.SetFloat("_CullMode", (float)CullMode.Off);
                        m.EnableKeyword("_ALPHATEST_ON");
                        m.EnableKeyword("_DOUBLESIDED_ON");
                        m.renderQueue = (int)RenderQueue.AlphaTest;
                        break;
                    default: // Built-in Standard
                        if (m.HasProperty("_Mode")) m.SetFloat("_Mode", 1f);
                        if (m.HasProperty("_Cutoff")) m.SetFloat("_Cutoff", 0.35f);
                        m.SetOverrideTag("RenderType", "TransparentCutout");
                        m.SetFloat("_SrcBlend", (float)BlendMode.One);
                        m.SetFloat("_DstBlend", (float)BlendMode.Zero);
                        m.SetFloat("_ZWrite", 1f);
                        m.EnableKeyword("_ALPHATEST_ON");
                        m.DisableKeyword("_ALPHABLEND_ON");
                        m.DisableKeyword("_ALPHAPREMULTIPLY_ON");
                        m.renderQueue = (int)RenderQueue.AlphaTest;
                        break;
                }
            }
            EditorUtility.SetDirty(m);
            return m;
        }
    }
}
