using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

/// <summary>
/// Keeps the glow visible on the Mobile quality tier.
///
/// The Mobile URP asset renders without HDR, so every emissive colour is clipped at 1 and a bloom tuned for HDR
/// (threshold ~0.9) has almost nothing above its threshold: crystals and mushrooms then read as flat bright paint.
/// While the active pipeline asset has HDR off, this swaps the volume onto a runtime copy of its profile whose
/// bloom is tuned for LDR (lower threshold, more intensity, wider scatter). With HDR on (PC) the authored profile
/// is used unchanged. Bloom cost is the same either way: only the numbers change, not the passes.
///
/// The copy is deep (every component cloned), so the profile asset on disk is never modified.
/// </summary>
[RequireComponent(typeof(Volume))]
[DisallowMultipleComponent]
public class LdrBloomBoost : MonoBehaviour
{
    [Tooltip("Bloom threshold when rendering without HDR (the authored HDR value is usually ~0.9).")]
    public float ldrThreshold = 0.68f;
    [Tooltip("Bloom intensity when rendering without HDR.")]
    public float ldrIntensity = 1.9f;
    [Tooltip("Bloom scatter when rendering without HDR: wider halos read as glow at phone resolutions.")]
    [Range(0f, 1f)] public float ldrScatter = 0.8f;

    private Volume volume;
    private VolumeProfile authored;
    private VolumeProfile ldrProfile;
    private int state = -1; // -1 unknown, 0 HDR (authored profile), 1 LDR (boosted copy)

    private void OnEnable()
    {
        volume = GetComponent<Volume>();
        if (authored == null) authored = volume.sharedProfile;
        state = -1;
        Refresh();
    }

    // The game can switch quality tier after the scene loads; this is one property read per frame.
    private void Update() => Refresh();

    private void Refresh()
    {
        if (authored == null) return;
        var asset = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
        int want = asset != null && !asset.supportsHDR ? 1 : 0;
        if (want == state) return;
        state = want;

        if (want == 0)
        {
            volume.sharedProfile = authored;
            return;
        }

        if (ldrProfile == null)
        {
            ldrProfile = ScriptableObject.CreateInstance<VolumeProfile>();
            ldrProfile.name = authored.name + " (LDR glow)";
            foreach (VolumeComponent c in authored.components)
            {
                if (c == null) continue;
                VolumeComponent copy = Instantiate(c);
                copy.name = c.name;
                ldrProfile.components.Add(copy);
            }

            if (ldrProfile.TryGet(out Bloom bloom))
            {
                bloom.threshold.Override(ldrThreshold);
                bloom.intensity.Override(ldrIntensity);
                bloom.scatter.Override(ldrScatter);
            }

            ldrProfile.isDirty = true;
        }

        volume.sharedProfile = ldrProfile;
    }

    private void OnDisable()
    {
        if (volume != null && authored != null) volume.sharedProfile = authored;
        state = -1;
    }

    private void OnDestroy()
    {
        if (ldrProfile == null) return;
        foreach (VolumeComponent c in ldrProfile.components) if (c != null) Destroy(c);
        Destroy(ldrProfile);
    }
}
