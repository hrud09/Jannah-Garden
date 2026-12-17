// Data for ZamanEnvironmentImporter: the exact ToonScapes "Spring Isles" settings Zaman's project uses,
// captured from his working copy on 2026-12-12. A fresh Asset Store import lacks them, and the importer
// re-applies them. Every entry is keyed by GUID, so it works wherever the pack sits in the project.
internal static class ZamanEnvironmentImporterData
{
    /// <summary>Android override for one texture (values as stored in the .meta file).</summary>
    internal readonly struct T
    {
        public readonly string Guid;
        public readonly int MaxSize, Format, Compression, Quality, Resize;
        public readonly bool IgnoreMipmapLimit;

        public T(string guid, int maxSize, int format, int compression, int quality, int resize, bool ignoreMipmapLimit)
        {
            Guid = guid; MaxSize = maxSize; Format = format; Compression = compression;
            Quality = quality; Resize = resize; IgnoreMipmapLimit = ignoreMipmapLimit;
        }
    }

    // Assets used to find the pack and to check it is fully imported.
    internal const string WindManagerGuid = "650d517be9220504a8d72b7fdf9831d1";       // Shared Assets/Scripts/WindManager.cs
    internal const string SurfaceShaderGuid = "69ee675e7bc38ea45a391995324ff95c";     // Shared Assets/Shaders/ToonScapes_Surface.shader
    internal const string VegetationMaterialGuid = "6d20a43f639466d4883889d4ae9b222f"; // Spring Isles/Models/Materials/TSI_Atlas_Vegetation_1A.mat
    internal const string TreePrefabGuid = "01d42df2f59ebb84c954877818037042";         // Spring Isles/Prefabs/Vegetation/Trees/TSI_Springleaf_Tree_04A.prefab

    /// <summary>Materials drawn through InstancedSceneryRenderer: Graphics.RenderMeshInstanced needs GPU instancing on.</summary>
    internal static readonly string[] InstancedMaterials =
    {
        "d6f7def694a2e9247b87bd1bd45ae734", // TSI_Atlas_1A
        "6d20a43f639466d4883889d4ae9b222f", // TSI_Atlas_Vegetation_1A
        "c91d562b23a2de544bd25a6eebcdd60b", // TSI_Background_Cliffs_1A
        "a784dff5a6068054e97455306d1d96df", // TSI_Grass_1A
        "baa80490acaaf1e47946e30b199dee87", // TSI_Lights_1A
        "a30a2176609f2d543b48ddbc6f74c421", // TSI_Metal_1A
        "edbe7b1c57e56d147a5556d4c95496b8", // TSI_Metal_2A
        "f193e8f4b8bcc8c48b5b8c242067a620", // TSI_Metal_3A
        "c1f0565f38c639c4db79ddfa37fa242e", // TSI_Pavement_1A
        "d77e22e868fe7c0449ff772b365e8e84", // TSI_Rocks_1A
        "c0ae4122d4dd13b49a0ffdd8605455c0", // TSI_Rocks_2A
        "e83b021d86072a848985db9ddb84d3ce", // TSI_Rocks_3A
        "c0aa1359e159341468cabbc8378d50e6", // TSI_Rocks_4A
        "bcdca076c31d63a409f76834fd1d355a", // TSI_Rocks_4B
        "31338e7891746554e8adfee2bcf6b3de", // TSI_Rocks_4C
        "8ba0a7a367e5c274f96f2b5f76d448c1", // TSI_Rocks_5A
        "675cad8e3353e50479bc6eb30f1d463a", // TSI_Rocks_6A
        "5b1d2d768e5c00b4e94bb674fa48ce3e", // TSI_Rocks_6B
        "967921b751a01ff48a732477a96a615a", // TSI_Rocks_6C
        "560c3b85cc6145c4d9764bd70f4813cd", // TSI_Rocks_7A
        "b76e24f47aa86234b80168ebb74df19e", // TSI_Rocks_7B
        "aaacdb14ce4bc38499951e8f7e372ada", // TSI_Rocks_8A
        "97483c386149e244f841c2db91b0c754", // TSI_Rocks_8B
        "46efac5cc3ed6c04384a403ab307b14e", // TSI_Rocks_8C
        "42812cf1baea82a4da8f288341a778ac", // TSI_Sand_1A
        "f2b33b7680c331443bcb93be0259cbed", // TSI_Stone_Ruins_1A
        "ed8f1d6a98c1d6c4e9cdaa6a03f5738e", // TSI_Stone_Ruins_1B
        "e0e57f479cde6b649a8f71514991996b", // TSI_Trees_1A
        "5b7c30fb1e440b94d8d2482d021c40ca", // TSI_Trees_2A
        "73620f038e7f5334eab97b7cb8c58cae", // TSI_Trees_3A
        "6ccbe6f9e2c101244886c11f05873f16", // TSI_Trees_4A
        "f9750b16d47a230449dcef8e39598cf1", // TSI_Wheat_1A
    };

    /// <summary>Android texture limits (max size, format 50 = ASTC 6x6, 4 = RGBA32 for the toon ramps).</summary>
    internal static readonly T[] AndroidTextures =
    {
        new T("41705468de8bed847aab6d64e42d7440", 512, 50, 1, 50, 0, false), // TS_Noise_Texture_1A.png
        new T("27050c4419b97e94aa9c8094c70d6406", 512, 50, 1, 50, 0, false), // TS_Noise_Texture_2A.png
        new T("ad4821d50f811bc40b13df16e1912c53", 512, 50, 1, 50, 0, false), // TS_Noise_Texture_3A.png
        new T("2e5206e8bc07a8a4782d57894cc13479", 512, 50, 1, 50, 0, false), // TS_Noise_Texture_4A.png
        new T("10aa64e755d29b74992ee2aed6d5535c", 1024, 50, 1, 50, 0, false), // TS_Normal_Texture_1A.png
        new T("5fae15e804cea204bab1ee1f4152acbe", 256, 4, 1, 50, 0, false), // TS_Toon_Ramp_1A.psd
        new T("a11a014e0c348a74faa410579a9405a7", 256, 4, 1, 50, 0, false), // TS_Toon_Ramp_1B.psd
        new T("a96fdc06ff8d0894291a3c4c52d49746", 256, 4, 1, 50, 0, false), // TS_Toon_Ramp_1C.psd
        new T("62ed797383387454f86cb4b985032c17", 256, 4, 1, 50, 0, false), // TS_Toon_Ramp_1D.psd
        new T("0cf887263f0a03841a4f505e76970ed1", 1024, 50, 1, 50, 0, false), // TSI_Fog_1A.png
        new T("37d9204865f38f748ae5d254bb565b7c", 1024, 50, 1, 50, 0, false), // TSI_Sun_Shaft_1A.png
        new T("2f18bb37ec16501438b415034cb664b6", 1024, 50, 1, 50, 0, false), // TSI_Water_Particle_1A.tga
        new T("bb1b8f45f18cbf849aeb61eae3b80693", 1024, 50, 1, 50, 0, false), // TSI_Moon_Texture_1A.tga
        new T("eda8b6c8a93001a4eb6a210e66ef9823", 1024, 50, 1, 50, 0, true), // TSI_Skybox_Background_01A.tga
        new T("4149bad537f951744888246b4409afaa", 1024, 50, 1, 50, 0, true), // TSI_Skybox_Midground_01A.tga
        new T("4f0fc98df3791f448bfae38a27a9e849", 256, 50, 1, 50, 0, true), // TSI_Skybox_Noise_01A.tga
        new T("57f8cfada3c91a3479917828640d0bdc", 1024, 50, 1, 50, 0, false), // TSI_Terrain_Earth_01D.tga
        new T("ea30fb36e15b7d24ca4f7f42333ed23f", 1024, 50, 1, 50, 0, false), // TSI_Terrain_Earth_01N.tga
        new T("4e857ebee6f66aa4ca7a8703841ca940", 1024, 50, 1, 50, 0, false), // TSI_Terrain_Earth_01NH.tga
        new T("126c76f50b9047f409b21697606f5814", 1024, 50, 1, 50, 0, false), // TSI_Terrain_Grass_01D.tga
        new T("59d0cc6655cc3464cbe0eb06af296ce0", 1024, 50, 1, 50, 0, false), // TSI_Terrain_Grass_01N.tga
        new T("93760f723d582944abf1061cb99efad3", 1024, 50, 1, 50, 0, false), // TSI_Terrain_Grass_01NH.tga
        new T("c8aa4152d8372214eb82609b1228bf0c", 1024, 50, 1, 50, 0, false), // TSI_Terrain_River_Rocks_01D.tga
        new T("a7097800d0dc8fa4ab79a2d9f9e91fef", 1024, 50, 1, 50, 0, false), // TSI_Terrain_River_Rocks_01NH.tga
        new T("9099ae22307ec014f97c8ffd3d6c01ae", 1024, 50, 1, 50, 0, false), // TSI_Terrain_Sand_01D.tga
        new T("91df89daa58b5dc4f9f240ef4899ad81", 1024, 50, 1, 50, 0, false), // TSI_Terrain_Sand_01N.tga
        new T("37fd8466e29d8d7438ffde4a0e096133", 1024, 50, 1, 50, 0, false), // TSI_Terrain_Sand_01NH.tga
        new T("26290ef5f7e00294ea03a44c37e93f20", 1024, 50, 1, 50, 0, false), // TSI_Terrain_Stone_01D.tga
        new T("db0dc3fbe7c1f34458472a2b46d2def1", 1024, 50, 1, 50, 0, false), // TSI_Terrain_Stone_01N.tga
        new T("dabee2f7562932048aa15f7e342e43f1", 1024, 50, 1, 50, 0, false), // TSI_Terrain_Stone_01NH.tga
        new T("4b2f5827a7c8b244e8878c929ea2deda", 1024, 50, 1, 50, 0, false), // TSI_Terrain_Stone_Pavement_01D.tga
        new T("c491ba45cc95e8644851fa2a8d7bf483", 1024, 50, 1, 50, 0, false), // TSI_Terrain_Stone_Pavement_01N.tga
        new T("35deaeaaa7c727e49a061ff64223d0f1", 1024, 50, 1, 50, 0, false), // TSI_BG_Cliff_01D.tga
        new T("f5acbbafce4da70438e5565782d52908", 512, 50, 1, 50, 0, false), // TSI_BG_Cliff_01N.tga
        new T("067439ad29c41594882c300f513990c9", 1024, 50, 1, 50, 0, false), // TSI_BG_Hill_01D.tga
        new T("05139207cfb01ea4195f2d50f1546dd5", 512, 50, 1, 50, 0, false), // TSI_BG_Hill_01N.tga
        new T("f8c2b063ff2703640b45d43da599ea81", 1024, 50, 1, 50, 0, false), // TSI_BG_Hill_02D.tga
        new T("6bd5957174f3a8846bb375ccc02e671c", 512, 50, 1, 50, 0, false), // TSI_BG_Hill_02N.tga
        new T("a96e3342814607842aaa79162b86a33a", 1024, 50, 1, 50, 0, false), // TSI_BG_Mountain_01D.tga
        new T("814ca97f958f1be45a63794bd9d5d57d", 512, 50, 1, 50, 0, false), // TSI_BG_Mountain_01N.tga
        new T("4d565d985a92c584abb3671fb68bb44a", 1024, 50, 1, 50, 0, false), // TSI_BG_Mountain_02D.tga
        new T("fcfc6a5dd928401498c0440156c787ef", 512, 50, 1, 50, 0, false), // TSI_BG_Mountain_02N.tga
        new T("e22ab74b304da6b4d89efa8f3ae161cb", 1024, 50, 1, 50, 0, false), // TSI_BG_Mountain_03D.tga
        new T("783fd55008103bf4d96335b49e8b2d50", 512, 50, 1, 50, 0, false), // TSI_BG_Mountain_03N.tga
        new T("cd90471170e612540b96f5618b070a32", 2048, 50, 1, 50, 0, false), // TSI_Atlas_1A.tga
        new T("7ac743466d828fd4e96266b7967ffb42", 512, 50, 1, 50, 0, false), // TSI_Atlas_1E.tga
        new T("930abd17621384d47841eb8b4cb023b8", 1024, 50, 1, 50, 0, false), // TSI_Atlas_1N.tga
        new T("d4b7ffc8e525cec4dad152ba6f843a2a", 2048, 50, 1, 50, 0, false), // TSI_Atlas_Vegetation_1A.tga
        new T("b33ee2be4c21090438cdb161b9c88a6c", 512, 50, 1, 50, 0, false), // TSI_Atlas_Vegetation_1E.tga
        new T("a60e76792222e98458ee3d443dd7cc43", 1024, 50, 1, 50, 0, false), // TSI_Atlas_Vegetation_1N.tga
        new T("e31e0c6abcf43a14c9feb08e5e794aff", 1024, 50, 1, 50, 0, false), // TSI_Background_Cliffs_1N.tga
        new T("f929da54dd1063742afaf27c2fe97b90", 1024, 50, 1, 50, 0, false), // TSI_Cliffs_Mask_1A.tga
        new T("2d9ea30926d386644a68be4cf2d890af", 1024, 50, 1, 50, 0, false), // TSI_Rocks_1N.tga
        new T("2e3f4971c80a3a44ca905e386153e2a4", 1024, 50, 1, 50, 0, false), // TSI_Rocks_2N.tga
        new T("d5c4a4a54a16de3459151df7cec4912d", 1024, 50, 1, 50, 0, false), // TSI_Rocks_3N.tga
        new T("a6eed0b9e222ef54593b4d8337442c32", 1024, 50, 1, 50, 0, false), // TSI_Rocks_4N.tga
        new T("7ab093a382952894b9ee88931d97e0b3", 1024, 50, 1, 50, 0, false), // TSI_Rocks_5N.tga
        new T("cf40876469892b94f8c4fbb581c8d01c", 1024, 50, 1, 50, 0, false), // TSI_Rocks_6N.tga
        new T("4ec2977d58b146f4ba5cbe3a93553481", 1024, 50, 1, 50, 0, false), // TSI_Rocks_7N.tga
        new T("39b3e33e025c29742a925841858167d0", 1024, 50, 1, 50, 0, false), // TSI_Rocks_8N.tga
        new T("072098d876179424496b45df5a90f69c", 1024, 50, 1, 50, 0, false), // TSI_Rocks_Mask_1A.tga
        new T("2c25a4b7a88639d4483e4ab5536a538a", 1024, 50, 1, 50, 0, false), // TSI_Rocks_Mask_2A.tga
        new T("8e76b68baf5e7ca40bfcee929340e3ef", 1024, 50, 1, 50, 0, false), // TSI_Rocks_Mask_3A.tga
        new T("a6bfb4ac22950ab48b34f35beeabee98", 1024, 50, 1, 50, 0, false), // TSI_Rocks_Mask_4A.tga
        new T("796a8658257dc7e4b913aa64fc495c3e", 1024, 50, 1, 50, 0, false), // TSI_Rocks_Mask_5A.tga
        new T("9d0dbd49dd721cb4e8f2b42be8bd2d59", 1024, 50, 1, 50, 0, false), // TSI_Rocks_Mask_6A.tga
        new T("5ea26f88db686eb498243a63cbe467f1", 1024, 50, 1, 50, 0, false), // TSI_Rocks_Mask_7A.tga
        new T("3d2591f0324cc7947bcb8206a2325153", 1024, 50, 1, 50, 0, false), // TSI_Rocks_Mask_8A.tga
        new T("a0713ecd2d4f9db4391f4b2493c3d7ad", 1024, 50, 1, 50, 0, false), // TSI_Stone_Ruins_Mask_1A.tga
    };
}
