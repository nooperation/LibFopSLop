/**
 * @file SMAAEdgeDetectV.glsl
 *
 * Ported from the Second Life Viewer's SMAA edge-detection vertex shader
 * (indra/newview/app_settings/shaders/class1/deferred/SMAAEdgeDetectV.glsl,
 * Copyright (C) 2024 Linden Research, Inc., LGPL-2.1) with the SMAA algorithm by
 * Jorge Jimenez et al. (Copyright (C) 2013, MIT license). The official full-screen
 * triangle uses a vec3 `position` attribute and the LL prelude; this adaptation
 * uses the viewer's vec2 `aPosition` attribute (location 0) and passes the same
 * texcoord/offset varyings to the shared SMAA.glsl functions.
 */

in vec2 aPosition;
out vec2 vary_texcoord0;
out vec4 vary_offset[3];

#define float4 vec4
#define float2 vec2
void SMAAEdgeDetectionVS(float2 texcoord,
                         out float4 offset[3]);

void main()
{
    gl_Position = vec4(aPosition, 0.0, 1.0);
    vary_texcoord0 = aPosition * 0.5 + 0.5;
    SMAAEdgeDetectionVS(vary_texcoord0, vary_offset);
}
