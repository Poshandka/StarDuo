// Shared by classic Metal and Metal 4; all samples stay inside the NVN crop.
#pragma once
static const char *dm_present_msl =
    "#include <metal_stdlib>\nusing namespace metal;\n"
    "struct V { float4 p [[position]]; float2 uv; };\n"
    "vertex V vs(uint id [[vertex_id]]) { float2 uv=float2((id<<1)&2,id&2);return {float4(uv*float2(2,-2)+float2(-1,1),0,1),uv}; }\n"
    "struct Crop { float4 rect; float4 edge; float4 fit; };\n"
    "fragment float4 fs(V in [[stage_in]],texture2d<float> t [[texture(0)]],sampler s [[sampler(0)]],constant Crop& c [[buffer(0)]]) {return t.sample(s,clamp(in.uv*c.rect.zw+c.rect.xy,c.edge.xy,c.edge.zw));}\n"
    // Extend the nearest true edge of the fitted picture. Blur grows continuously
    // with distance from that edge, instead of drawing a second enlarged scene.
    "fragment float4 ambient_fs(V in [[stage_in]],texture2d<float> t [[texture(0)]],sampler s [[sampler(0)]],constant Crop& c [[buffer(0)]]) {\n"
    "float2 p=(in.p.xy-c.fit.xy)/max(c.fit.zw,float2(1));float2 outside=max(-p,p-1);if(all(outside<=0))discard_fragment();\n"
    "bool vertical=outside.y>outside.x;float distance=max(outside.x*c.fit.z,outside.y*c.fit.w);float blend=1-exp(-distance/100.0);\n"
    "float2 uv=clamp(p,float2(0),float2(1))*c.rect.zw+c.rect.xy;float2 axis=vertical?float2(c.rect.z,0):float2(0,c.rect.w);float sigma=blend*0.025;float3 sum=0;float weights=0;\n"
    // Dense taps stay below the pixel-art block width at the tested resolutions;
    // sparse, widely spaced taps alias tile patterns into repeated streaks.
    "for(int k=-20;k<=20;k++){float q=float(k)/10.0;float w=exp(-0.5*q*q);sum+=w*t.sample(s,clamp(uv+axis*(q*sigma),c.edge.xy,c.edge.zw)).rgb;weights+=w;}\n"
    "return float4((sum/weights)*(1-0.16*blend),1);}\n";
