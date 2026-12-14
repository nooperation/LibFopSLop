/**
 * @file SMAANeighborhoodBlendV.glsl
 *
 * Ported from the Second Life Viewer's SMAA neighborhood-blend vertex shader
 * (indra/newview/app_settings/shaders/class1/deferred/SMAANeighborhoodBlendV.glsl,
 * Copyright (C) 2024 Linden Research, Inc., LGPL-2.1) with the SMAA algorithm by
 * Jorge Jimenez et al. (Copyright (C) 2013, MIT license). The official vec3
 * `position` attribute and LL prelude matrix uniform are replaced by the viewer's
 * vec2 `aPosition` attribute (location 0).
 */

in vec2 aPosition;
out vec2 vary_texcoord0;
out vec4 vary_offset;

#define float4 vec4
#define float2 vec2
void SMAANeighborhoodBlendingVS(float2 texcoord,
                                out float4 offset);

void main()
{
    gl_Position = vec4(aPosition, 0.0, 1.0);
    vary_texcoord0 = aPosition * 0.5 + 0.5;
    SMAANeighborhoodBlendingVS(vary_texcoord0, vary_offset);
}
