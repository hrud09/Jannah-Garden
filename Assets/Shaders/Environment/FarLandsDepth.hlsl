// Shared clip-space position for the scenery OUTSIDE the playable terrain (Far Lands ground, background tree
// cards, skyline mountains), so a short camera far plane never cuts it.
//
// On phones MobileEnvironmentOptimizer pulls the camera far plane in to ~170 m, but the surroundings run out
// to kilometres. Every vertex keeps its true screen position (x, y, w from the real projection) and only its
// depth is changed:
//   * closer than 97% of the far plane: the camera's own depth, so this scenery sorts exactly against the
//     terrain, trees and buildings around it (the ground ring starts right at the terrain edge);
//   * farther (true distance, also for vertices beside or behind the camera): distance is mapped
//     logarithmically into the thin depth slice between 97% of the far plane
//     and the far plane itself, out to FAR_LANDS_MAX_DISTANCE. Nothing is ever far-clipped, and the far
//     scenery still occludes itself correctly (foothills in front of mountains, trees in front of hills).
// The slice is read from the camera's own projection matrix, so it works with reversed and normal depth.
// Ordinary objects in the last 3% of the far plane can be overdrawn by far scenery behind them; they are
// within a few metres of being far-clipped anyway.
// Orthographic cameras (the minimap) get nothing.
#ifndef JANNAH_FAR_LANDS_DEPTH_INCLUDED
#define JANNAH_FAR_LANDS_DEPTH_INCLUDED

#define FAR_LANDS_MAX_DISTANCE 40000.0
#define FAR_LANDS_SLICE_START 0.97

float4 FarLandsClipPos(float3 positionWS)
{
    float4 cs = TransformWorldToHClip(positionWS);
    float farPlane = _ProjectionParams.z;
    float sliceStart = farPlane * FAR_LANDS_SLICE_START;
    // Chosen by true distance, not by w: a far vertex to the side of or BEHIND the camera (w <= 0, e.g. a
    // corner of a kilometre-wide mountain triangle) must land in the slice too. Kept at its real depth it
    // would drag the visible part of its triangle in front of nearer far-lands geometry.
    float dist = distance(positionWS, _WorldSpaceCameraPos);
    if (dist > sliceStart)
    {
        float4x4 p = GetViewToHClipMatrix();
        // NDC depth at the slice start and at the far plane (view-space z is -distance).
        float dStart = (p[2][2] * -sliceStart + p[2][3]) / sliceStart;
        float dFar = (p[2][2] * -farPlane + p[2][3]) / farPlane;
        float t = saturate(log(dist / sliceStart) / log(FAR_LANDS_MAX_DISTANCE / sliceStart));
        cs.z = lerp(dStart, dFar, t * 0.998) * cs.w;
    }
    if (unity_OrthoParams.w > 0.5) cs = float4(2, 2, 2, 1);
    return cs;
}

// Aerial perspective: 0 near the camera, rising with distance toward the horizon colour.
half FarLandsHaze(float3 positionWS, float start, float halfDistance, half maxHaze)
{
    float d = max(0.0, distance(positionWS, _WorldSpaceCameraPos) - start);
    return maxHaze * (1.0 - exp2(-d / max(1.0, halfDistance)));
}

#endif
