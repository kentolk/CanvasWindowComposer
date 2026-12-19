using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.D3DCompiler;

namespace CanvasDesktop;

/// <summary>
/// One suspended-window ghost card for <see cref="GridRenderer.SetGhostVisuals"/>:
/// the world-space rect to draw and the card-atlas slot (-1 = flat fallback).
/// </summary>
internal readonly record struct GhostVisual(WorldRect Rect, int Slot);

/// <summary>
/// Renders an adaptive infinite grid using D3D11 + HLSL pixel shader.
/// Uses Vortice.Windows for clean DirectX interop.
/// </summary>
internal sealed class GridRenderer : IDisposable
{
    private const int FullscreenTriangleVertexCount = 3;
    private const int VsyncInterval = 1;
    private const int RenderThreadJoinTimeoutMs = 1000;
    private const int CbAlignmentMask = 15; // 16-byte alignment

    private ID3D11Device? _device;
    private ID3D11DeviceContext? _context;
    private IDXGISwapChain? _swapChain;
    private ID3D11RenderTargetView? _rtv;
    private ID3D11PixelShader? _pixelShader;
    private ID3D11VertexShader? _vertexShader;
    private ID3D11Buffer? _constantBuffer;
    private ID3D11Buffer? _monitorBuffer;
    private ID3D11ShaderResourceView? _monitorSrv;
    private ID3D11Buffer? _zoneBuffer;
    private ID3D11ShaderResourceView? _zoneSrv;
    private ID3D11Buffer? _guideBuffer;
    private ID3D11ShaderResourceView? _guideSrv;
    private ID3D11Buffer? _clusterBuffer;
    private ID3D11ShaderResourceView? _clusterSrv;
    private ID3D11Buffer? _ghostBuffer;
    private ID3D11ShaderResourceView? _ghostSrv;
    private ID3D11Texture2D? _ghostAtlas;
    private ID3D11ShaderResourceView? _ghostAtlasSrv;
    private ID3D11SamplerState? _ghostSampler;
    private ID3D11Buffer? _outlineBuffer;
    private ID3D11ShaderResourceView? _outlineSrv;
    private ID3D11Buffer? _markerBuffer;
    private ID3D11ShaderResourceView? _markerSrv;
    private ID3D11Buffer? _audioBuffer;
    private ID3D11ShaderResourceView? _audioSrv;
    private ID3D11Texture2D? _wallpaperTex;
    private ID3D11ShaderResourceView? _wallpaperTexSrv;
    private ID3D11SamplerState? _wallpaperSampler;
    private ID3D11PixelShader? _wallpaperShader;
    private int _width, _height;

    private const int MonitorBufferCapacity = 16;
    private const int MonitorStructBytes = 16;

    private const int ZoneBufferCapacity = WorkingSpaces.SlotCount;
    private const int ZoneStructBytes = 16;
    private const int GuideBufferCapacity = 32;
    private const int ClusterBufferCapacity = 256;
    private const int VisualStructBytes = 16;

    // Ghost cards (step 7.3): five plain floats per ghost (x0, y0, x1, y1,
    // slot), so the stride is unambiguous. Cards are composed at fixed size
    // (GhostCardComposer) and tile the atlas 4 across.
    public const int GhostBufferCapacity = 16;
    private const int GhostStructBytes = 20;
    private const int GhostStructFloats = 5;
    private const int GhostCardWidth = 512;
    private const int GhostCardHeight = 384;
    private const int GhostCardBytes = GhostCardWidth * GhostCardHeight * 4;
    private const int GhostSlotsPerRow = 4;
    private const int GhostAtlasWidth = GhostSlotsPerRow * GhostCardWidth;      // 2048
    private const int GhostAtlasHeight = (GhostBufferCapacity / GhostSlotsPerRow) * GhostCardHeight; // 1536

    // Overlay markers (step 8.1): monitor outline rects (left, top, right,
    // bottom — already projected to pass-local screen px) and marker points
    // (x, y, kind; kind 0 = bookmark pin, 1 = Home crosshair).
    public const int OutlineBufferCapacity = 16;
    public const int MarkerBufferCapacity = 32;
    private const int MarkerStructBytes = 12;
    private const int MarkerStructFloats = 3;

    // Audio highlight (step 17): world rects of windows whose process sounds,
    // drawn as soft pulsing frames. Same 16-byte visual stride as zones and
    // clusters (float2 mn, float2 mx).
    public const int AudioBufferCapacity = 32;

    [StructLayout(LayoutKind.Sequential)]
    private struct GridConstants
    {
        public float CamX, CamY;
        public float Zoom;
        public float ScreenW, ScreenH;
        public float Time;
        public float DpiScale;
        public float PanAccumX, PanAccumY;
        public float PassOffX, PassOffY;
        public float TileW, TileH;
        public int MonitorCount;
        public int IsPrimary;
        public int ZoneCount;
        public int _pad1;
        public int GuideCount;
        public int ClusterCount;
        public int DrawGrid;
        public int GhostCount;
        public int MarkerCount;
        public int OutlineCount;
        public int WallpaperMode;
        public int AudioCount;
    }

    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();

    private static byte[]? _vsBytecode;
    private static byte[]? _psBytecode;

    public static bool CompileShaders()
    {
        Compiler.Compile(ShaderSource, "VSMain", "", "vs_5_0", out var vsBlob, out var vsErr);
        if (vsBlob == null)
        {
            string error = vsErr == null ? "No compiler diagnostics were returned." : Encoding.UTF8.GetString(vsErr.AsSpan()).TrimEnd('\0');
            vsErr?.Dispose();
            throw new InvalidOperationException($"Grid vertex shader compilation failed: {error}");
        }
        vsErr?.Dispose();

        Compiler.Compile(ShaderSource, "PSMain", "", "ps_5_0", out var psBlob, out var psErr);
        if (psBlob == null)
        {
            string error = psErr == null ? "No compiler diagnostics were returned." : Encoding.UTF8.GetString(psErr.AsSpan()).TrimEnd('\0');
            vsBlob.Dispose();
            psErr?.Dispose();
            throw new InvalidOperationException($"Grid pixel shader compilation failed: {error}");
        }
        psErr?.Dispose();

        _vsBytecode = vsBlob.AsSpan().ToArray();
        _psBytecode = psBlob.AsSpan().ToArray();

        vsBlob.Dispose();
        psBlob.Dispose();
        return true;
    }

    private const string ShaderSource = @"
cbuffer GridCB : register(b0)
{
    float2 camPos;
    float zoom;
    float screenW;
    float screenH;
    float time;
    float dpiScale;
    float panAccumX;
    float panAccumY;
    float passOffX;
    float passOffY;
    float tileW;
    float tileH;
    int monitorCount;
    int isPrimary;
    int zoneCount;
    int _pad1;
    int guideCount;
    int clusterCount;
    int drawGrid;
    int ghostCount;
    int markerCount;
    int outlineCount;
    int wallpaperMode;
    int audioCount;
};

struct MonitorRect
{
    float2 offset;
    float2 size;
};
StructuredBuffer<MonitorRect> monitors : register(t0);

struct ZoneRect
{
    float2 mn;
    float2 mx;
};
StructuredBuffer<ZoneRect> zones : register(t1);

struct GuideData
{
    float position;
    float start;
    float end;
    float isVertical;
};
StructuredBuffer<GuideData> guides : register(t2);

struct ClusterRect
{
    float2 mn;
    float2 mx;
};
StructuredBuffer<ClusterRect> clusters : register(t3);

// Ghost card (step 7.3): suspended-window placeholder. mn/mx are canvas world
// coords; slot indexes the card atlas (-1 = flat fallback tint). Five plain
// floats, no float2, so the structured-buffer stride stays unambiguous at 20.
struct GhostData
{
    float x0;
    float y0;
    float x1;
    float y1;
    float slot;
};
StructuredBuffer<GhostData> ghosts : register(t4);

Texture2D ghostAtlas : register(t5);
SamplerState ghostSampler : register(s0);

struct OutlineRect
{
    float left;
    float top;
    float right;
    float bottom;
};
StructuredBuffer<OutlineRect> outlines : register(t6);

struct MarkerPointData
{
    float x;
    float y;
    float kind; // 0 = bookmark pin, 1 = Home crosshair
};
StructuredBuffer<MarkerPointData> markers : register(t7);

Texture2D wallpaperTex : register(t8);
SamplerState wallpaperSampler : register(s1);

// Audio highlight (step 17): world-space rects of sounding windows.
struct AudioRect
{
    float2 mn;
    float2 mx;
};
StructuredBuffer<AudioRect> audioRects : register(t9);

static const float GHOST_CARD_W = 512.0;
static const float GHOST_CARD_H = 384.0;
static const float GHOST_SLOTS_PER_ROW = 4.0;
static const float GHOST_ATLAS_W = 2048.0;
static const float GHOST_ATLAS_H = 1536.0;
static const float GhostCardAlpha = 0.85;

// Signed distance from p to a rounded rect [mn, mx] with corner radius r.
// Negative inside, positive outside, zero on the edge.
float sdfRoundedRect(float2 p, float2 mn, float2 mx, float r)
{
    float2 halfSize = (mx - mn) * 0.5;
    float2 center = (mx + mn) * 0.5;
    r = min(r, min(halfSize.x, halfSize.y));
    float2 q = abs(p - center) - halfSize + r;
    return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r;
}

// Sample one atlas slot. `t` is 0..1 within the card; inset by half a texel so
// bilinear filtering cannot bleed a neighbouring slot in at the edges.
float4 sampleGhostCard(float slot, float2 t)
{
    if (slot < 0.0) return float4(0.0, 0.0, 0.0, 0.0);
    float2 inset = clamp(t,
        float2(0.5 / GHOST_CARD_W, 0.5 / GHOST_CARD_H),
        float2(1.0 - 0.5 / GHOST_CARD_W, 1.0 - 0.5 / GHOST_CARD_H));
    float col = fmod(slot, GHOST_SLOTS_PER_ROW);
    float row = floor(slot / GHOST_SLOTS_PER_ROW);
    float2 uv = (float2(col, row) + inset) *
                float2(GHOST_CARD_W / GHOST_ATLAS_W, GHOST_CARD_H / GHOST_ATLAS_H);
    return ghostAtlas.SampleLevel(ghostSampler, uv, 0);
}

struct VSOut
{
    float4 pos : SV_Position;
    float2 uv : TEXCOORD0;
};

VSOut VSMain(uint id : SV_VertexID)
{
    VSOut o;
    o.uv = float2((id << 1) & 2, id & 2);
    o.pos = float4(o.uv * 2.0 - 1.0, 0.0, 1.0);
    o.pos.y = -o.pos.y;
    return o;
}

// Anti-aliased grid line
float gridLine(float coord, float spacing, float lineWidth)
{
    float d = abs(frac(coord / spacing + 0.5) - 0.5) * spacing;
    float aa = fwidth(coord) * 1.5;
    return 1.0 - smoothstep(lineWidth - aa, lineWidth + aa, d);
}

// Dashed pattern: returns 0 or 1
float dashPattern(float coord, float dashLen, float offset)
{
    return step(0.5, frac((coord + offset) / dashLen));
}

// X mark at grid intersections: two diagonal lines crossing
float xMark(float2 localPos, float size, float lineWidth)
{
    float aa = fwidth(localPos.x) * 1.5;
    float d1 = abs(localPos.x - localPos.y);
    float d2 = abs(localPos.x + localPos.y);
    float line1 = 1.0 - smoothstep(lineWidth - aa, lineWidth + aa, d1);
    float line2 = 1.0 - smoothstep(lineWidth - aa, lineWidth + aa, d2);
    float mask = step(abs(localPos.x), size) * step(abs(localPos.y), size);
    return saturate(line1 + line2) * mask;
}

// Tiled X marks at regular spacing
float xGrid(float2 wp, float spacing, float xSize, float lineWidth)
{
    float2 cell = frac(wp / spacing + 0.5) - 0.5;
    float2 localPos = cell * spacing;
    return xMark(localPos, xSize, lineWidth);
}

// Grid level of a line: coarsest spacing that aligns to this position.
// Uses trailing zeros of the grid index to find which zoom level the line belongs to.
float lineLevel(float coord, float spacing)
{
    uint n = (uint)abs(round(coord / spacing));
    if (n == 0) return spacing * 32.0;
    uint tz = min(firstbitlow(n), 5u);
    return spacing * pow(2.0, (float)tz);
}

// Dashed grid — lineLevel affects brightness, not spacing
float dashedGrid(float2 wp, float spacing, float lw, float z, int spMul)
{
    float logZ = log2(z * 100.0 / 80.0);
    float blend = logZ - floor(logZ);
    float ps = spacing * 0.03125 * pow(2.0, (float)spMul);
    float lineX = gridLine(wp.x, spacing, lw);
    float lineY = gridLine(wp.y, spacing, lw);
    float dashX = dashPattern(wp.y, ps, ps * 0.25);
    float dashY = dashPattern(wp.x, ps, ps * 0.25);
    float lvlX = lineLevel(wp.x, spacing);
    float lvlY = lineLevel(wp.y, spacing);
    float tzX = log2(lvlX / spacing);
    float tzY = log2(lvlY / spacing);
    float fadeX = smoothstep(0.0, 0.4, blend + tzX * 0.2);
    float fadeY = smoothstep(0.0, 0.4, blend + tzY * 0.2);
    float brightX = 1.0 + tzX * 0.3;
    float brightY = 1.0 + tzY * 0.3;
    return lineX * dashX * fadeX * brightX + lineY * dashY * fadeY * brightY;
}

// === Nebula effect (from shadertoy.com/view/sdlyz8) ===
float nebRandom(float2 st)
{
    return frac(sin(dot(st, float2(12.9898, 78.233))) * 43758.5453123);
}

float nebNoise(float2 st)
{
    float2 i = floor(st);
    float2 f = frac(st);
    float a = nebRandom(i);
    float b = nebRandom(i + float2(1.0, 0.0));
    float c = nebRandom(i + float2(0.0, 1.0));
    float d = nebRandom(i + float2(1.0, 1.0));
    float2 u = f * f * (3.0 - 2.0 * f);
    return lerp(a, b, u.x) + (c - a) * u.y * (1.0 - u.x) + (d - b) * u.x * u.y;
}

float nebFbm(float2 st)
{
    float v = 0.0;
    float a = 0.5;
    float2 shift = float2(100.0, 100.0);
    float cs = cos(0.5);
    float sn = sin(0.5);
    float2x2 rot = float2x2(cs, sn, -sn, cs);
    for (int i = 0; i < 5; i++)
    {
        v += a * nebNoise(st);
        st = mul(rot, st) * 2.0 + shift;
        a *= 0.5;
    }
    return v;
}

float3 nebula(float2 uv, float t)
{
    float2 st = uv * 3.0;
    float2 q;
    q.x = nebFbm(st);
    q.y = nebFbm(st + float2(1.0, 0.0));
    float2 r;
    r.x = nebFbm(st + q + float2(1.7, 9.2) + 0.15 * t);
    r.y = nebFbm(st + q + float2(8.3, 2.8) + 0.126 * t);
    float f = nebFbm(st + r);
    float3 color = lerp(float3(0.05, 0.0, 0.1), float3(0.1, 0.1, 0.08), saturate(f * f * 4.0));
    color = lerp(color, float3(0.0, 0.0, 0.03), saturate(length(q)));
    color = lerp(color, float3(0.1, 0.15, 0.15), saturate(length(r.x)));
    return (f * f * f + 0.6 * f * f + 0.5 * f) * color;
}

float4 PSMain(VSOut input) : SV_Target
{
    float2 screenPos = input.uv * float2(screenW, screenH);

    float2 worldPos = (screenPos + float2(passOffX, passOffY)) / zoom + camPos;
    float3 color = float3(0.0, 0.0, 0.0);
    float visualAlpha = 0.0;

    if (wallpaperMode == 1)
    {
        // Tiled wallpaper image, sampled in world space; the sampler's
        // addressing (wrap vs mirror) was chosen when the texture was made.
        float2 tuv = worldPos / float2(tileW, tileH);
        color = wallpaperTex.Sample(wallpaperSampler, tuv).rgb;
        visualAlpha = 1.0;
    }

    if (drawGrid != 0)
    {

    // === Adaptive grid spacing (doubles per zoom level) ===
    float logZoom = log2(zoom * 100.0 / 80.0);
    float zoomLevel = floor(logZoom);
    float levelBlend = logZoom - zoomLevel;

    float gridBase  = 100.0 * pow(2.0, -zoomLevel);
    float gridMajor = gridBase * 5.0;
    float gridSub   = gridMajor * 0.5;

    float lineWidth = 0.4 / zoom;

    // === Line detection per grid tier (highest priority wins) ===
    float minPx = dpiScale / zoom;
    float originWidth = max(0.15 / zoom, minPx * 0.5);

    float origin = saturate(
        gridLine(worldPos.x, 1e6, originWidth) +
        gridLine(worldPos.y, 1e6, originWidth));

    float major = saturate(
        gridLine(worldPos.x, gridMajor, lineWidth) +
        gridLine(worldPos.y, gridMajor, lineWidth));

    float sub = saturate(
        gridLine(worldPos.x, gridSub, lineWidth * 0.8) +
        gridLine(worldPos.y, gridSub, lineWidth * 0.8));

    float brightness = smoothstep(0.005, 0.3, zoom);

    // === Nebula background (screen-fixed, fades in at max zoom-out) ===
    float nebulaBlend = smoothstep(0.7, 0.05, zoom);
    float2 nebulaUV = input.uv * float2(screenW / screenH, 1.0) - float2(panAccumX, panAccumY) * 0.000002;
    color = lerp(float3(0.04, 0.045, 0.05), nebula(nebulaUV, time), nebulaBlend);

    // === Grid lines (exclusive priority chain — no overlaps) ===
    float3 gridGlow = float3(0, 0, 0);
    if (origin > 0.01)
    {
        float g = 0.5 + 0.5 * smoothstep(0.01, 0.5, zoom);
        gridGlow = float3(0.4, 0.85, 1.0) * origin * 0.8 * g;
    }
    else if (major > 0.01)
    {
        float p = dashedGrid(worldPos, gridMajor, lineWidth * 0.8, zoom, 0);
        gridGlow = float3(0.75, 0.85, 0.9) * saturate(p) * 0.70 * brightness;
    }
    else if (sub > 0.01)
    {
        float p = dashedGrid(worldPos, gridSub, lineWidth * 0.6, zoom, 1);
        gridGlow = float3(0.65, 0.75, 0.8) * saturate(p) * 0.40 * brightness * levelBlend;
    }
    color += gridGlow;

    {
        // Decorative marks with pan-parallax
        float2 pan = float2(panAccumX, panAccumY);
        float spacing = 0.5;
        float markSize = 0.012;
        float msqrSize = 0.008;
        float dotsSize = 0.0015;
        float markWidth = 0.001;
        float t = saturate((zoom - 0.4) / 0.4);
        float fade = t * t;
        float2 farPos = screenPos * 0.0015;
        float2 markUV = farPos - pan * 0.0005;
        float2 msqrUV = farPos - pan * 0.00045;
        float2 dotsUV = farPos - pan * 0.0004;
        float marks = xGrid(markUV,                 spacing,       markSize, markWidth);
        float msqr  = xGrid(msqrUV + spacing * 0.5, spacing,       msqrSize, msqrSize);
        float dots  = xGrid(dotsUV + spacing,       spacing * 0.5, dotsSize, dotsSize);

        float3 glow = float3(0.0, 0.9, 1.0) * saturate(marks) * 0.8
                    + float3(0.0, 0.7, 0.9) * saturate(msqr) * 0.2
                    + float3(0.0, 0.9, 1.0) * saturate(dots) * 0.4;
        color += glow * fade;
    }

    if (isPrimary != 0)
    {
        for (int mi = 0; mi < monitorCount; mi++)
        {
            float2 mOff  = monitors[mi].offset;
            float2 mSize = monitors[mi].size;

            float2 mOrigin = float2(screenW, screenH) * 0.5
                            - mSize * zoom * 0.5
                            + (mOff - float2(passOffX, passOffY)) * zoom;
            float vw = mSize.x * zoom;
            float vh = mSize.y * zoom;
            float arm = min(vw, vh) * 0.025;
            float lw = 3.0;

            float2 p = screenPos - mOrigin;
            float nearX = min(p.x, vw - p.x);
            float nearY = min(p.y, vh - p.y);
            bool inside = p.x >= 0 && p.x <= vw && p.y >= 0 && p.y <= vh;
            float onEdgeX = step(nearX, lw) * step(nearY, arm);
            float onEdgeY = step(nearY, lw) * step(nearX, arm);
            float corners = inside ? saturate(onEdgeX + onEdgeY) : 0;

            color += float3(0.0, 0.7, 1.0) * saturate(corners) * 0.4;
        }
    }

    // Working Space zone borders: 1px screen-space rectangles. World->screen
    // inverts the shader's own mapping: screenPos = (world - camPos) * zoom - passOff.
    if (zoneCount > 0)
    {
        float3 zoneColor = float3(0.35, 1.00, 0.45);
        for (int zi = 0; zi < zoneCount; zi++)
        {
            float2 s0 = (zones[zi].mn - camPos) * zoom - float2(passOffX, passOffY);
            float2 s1 = (zones[zi].mx - camPos) * zoom - float2(passOffX, passOffY);
            float2 c = 0.5 * (s0 + s1);
            float2 h = 0.5 * (s1 - s0);
            float2 q = abs(screenPos - c) - h;
            float sd = max(q.x, q.y) + length(max(q, float2(0.0, 0.0)));
            color += zoneColor * (1.0 - smoothstep(0.5, 1.5, abs(sd))) * 0.9;
        }
    }
    }

    if (guideCount > 0)
    {
        for (int gi = 0; gi < guideCount; gi++)
        {
            float isVertical = guides[gi].isVertical;
            float coordinate = isVertical != 0.0
                ? (guides[gi].position - camPos.x) * zoom - passOffX
                : (guides[gi].position - camPos.y) * zoom - passOffY;
            float start = isVertical != 0.0
                ? (guides[gi].start - camPos.y) * zoom - passOffY
                : (guides[gi].start - camPos.x) * zoom - passOffX;
            float end = isVertical != 0.0
                ? (guides[gi].end - camPos.y) * zoom - passOffY
                : (guides[gi].end - camPos.x) * zoom - passOffX;
            float axis = isVertical != 0.0 ? screenPos.x : screenPos.y;
            float span = isVertical != 0.0 ? screenPos.y : screenPos.x;
            float guideLineMask = 1.0 - smoothstep(0.7, 1.8, abs(axis - coordinate));
            float inSpan = step(min(start, end), span) * step(span, max(start, end));
            float mask = guideLineMask * inSpan;
            color += float3(1.0, 0.72, 0.18) * mask * 0.95;
            visualAlpha = max(visualAlpha, mask);
        }
    }

    if (clusterCount > 0)
    {
        for (int ci = 0; ci < clusterCount; ci++)
        {
            float2 s0 = (clusters[ci].mn - camPos) * zoom - float2(passOffX, passOffY);
            float2 s1 = (clusters[ci].mx - camPos) * zoom - float2(passOffX, passOffY);
            float2 centre = 0.5 * (s0 + s1);
            float2 halfSize = 0.5 * (s1 - s0);
            float2 q = abs(screenPos - centre) - halfSize;
            float outsideDistance = length(max(q, float2(0.0, 0.0)));
            float insideDistance = min(max(q.x, q.y), 0.0);
            float border = 1.0 - smoothstep(1.0, 2.2, abs(outsideDistance + insideDistance));
            float inside = step(max(q.x, q.y), 0.0);
            color = lerp(color, float3(0.05, 0.55, 0.95), inside * 0.10);
            color += float3(0.05, 0.72, 1.0) * border * 0.9;
            visualAlpha = max(visualAlpha, max(border, inside * 0.10));
        }
    }

    if (ghostCount > 0)
    {
        for (int gi = 0; gi < ghostCount; gi++)
        {
            float2 s0 = (float2(ghosts[gi].x0, ghosts[gi].y0) - camPos) * zoom - float2(passOffX, passOffY);
            float2 s1 = (float2(ghosts[gi].x1, ghosts[gi].y1) - camPos) * zoom - float2(passOffX, passOffY);
            float sd = sdfRoundedRect(screenPos, s0, s1, 6.0);
            if (sd >= 0.5) continue; // fully outside this card (with AA margin)
            float cover = 1.0 - smoothstep(-0.5, 0.5, sd);
            float border = 1.0 - smoothstep(0.0, 1.5, abs(sd + 1.0));
            float2 t = (screenPos - s0) / max(s1 - s0, float2(0.001, 0.001));
            float4 card = sampleGhostCard(ghosts[gi].slot, t);
            float3 fill = lerp(float3(0.15, 0.16, 0.19), card.rgb, saturate(card.a));
            color = lerp(color, fill, cover * GhostCardAlpha);
            color += float3(0.45, 0.75, 1.0) * border * 0.8;
            visualAlpha = max(visualAlpha, max(cover * GhostCardAlpha, border * 0.8));
        }
    }

    if (outlineCount > 0)
    {
        // Monitor outlines: 1px screen-space rects at their projected positions.
        for (int oi = 0; oi < outlineCount; oi++)
        {
            float2 o0 = float2(outlines[oi].left, outlines[oi].top);
            float2 o1 = float2(outlines[oi].right, outlines[oi].bottom);
            float2 oc = 0.5 * (o0 + o1);
            float2 oh = 0.5 * (o1 - o0);
            float2 oq = abs(screenPos - oc) - oh;
            float osd = max(oq.x, oq.y) + length(max(oq, float2(0.0, 0.0)));
            float omask = 1.0 - smoothstep(0.5, 1.5, abs(osd));
            color += float3(0.50, 0.55, 0.62) * omask * 0.75;
            visualAlpha = max(visualAlpha, omask * 0.75);
        }
    }

    if (markerCount > 0)
    {
        for (int mk = 0; mk < markerCount; mk++)
        {
            float2 d = screenPos - float2(markers[mk].x, markers[mk].y);
            if (markers[mk].kind < 0.5)
            {
                // Bookmark pin: amber ring + center dot.
                float dist = length(d);
                float ring = 1.0 - smoothstep(0.7, 1.7, abs(dist - 5.0));
                float dot = 1.0 - smoothstep(1.0, 2.0, dist);
                float mask = saturate(ring + dot);
                color += float3(1.0, 0.72, 0.18) * mask * 0.9;
                visualAlpha = max(visualAlpha, mask * 0.9);
            }
            else
            {
                // Home crosshair: 1px arms plus a small ring, cyan.
                float armX = (1.0 - smoothstep(0.5, 1.5, abs(d.y))) * step(abs(d.x), 12.0);
                float armY = (1.0 - smoothstep(0.5, 1.5, abs(d.x))) * step(abs(d.y), 12.0);
                float hring = 1.0 - smoothstep(0.7, 1.7, abs(length(d) - 3.5));
                float mask = saturate(armX + armY + hring);
                color += float3(0.4, 0.85, 1.0) * mask * 0.9;
                visualAlpha = max(visualAlpha, mask * 0.9);
            }
        }
    }

    if (audioCount > 0)
    {
        // Audio highlight (step 17): soft pulsing frame around windows whose
        // process sounds. The pulse rides the existing `time` uniform, so it
        // costs nothing extra at vsync pace.
        float pulse = 0.55 + 0.45 * sin(time * 4.0);
        float3 audioColor = float3(0.35, 1.0, 0.55);
        for (int ai = 0; ai < audioCount; ai++)
        {
            float2 s0 = (audioRects[ai].mn - camPos) * zoom - float2(passOffX, passOffY);
            float2 s1 = (audioRects[ai].mx - camPos) * zoom - float2(passOffX, passOffY);
            float2 centre = 0.5 * (s0 + s1);
            float2 halfSize = 0.5 * (s1 - s0);
            float2 q = abs(screenPos - centre) - halfSize;
            float outsideDistance = length(max(q, float2(0.0, 0.0)));
            float insideDistance = min(max(q.x, q.y), 0.0);
            float sd = outsideDistance + insideDistance;
            float border = 1.0 - smoothstep(1.0, 2.5, abs(sd));
            float halo = exp(-max(sd, 0.0) * 0.04) * 0.30;
            float mask = saturate(border * 0.85 + halo) * pulse;
            color += audioColor * mask;
            visualAlpha = max(visualAlpha, mask);
        }
    }

    return float4(color, (drawGrid != 0 || wallpaperMode != 0) ? 1.0 : visualAlpha);
}
";

    public bool Initialize(IntPtr hwnd, int width, int height)
    {
        _width = width;
        _height = height;

        var swapDesc = new SwapChainDescription
        {
            BufferCount = 1,
            BufferDescription = new ModeDescription((uint)width, (uint)height, Format.R8G8B8A8_UNorm),
            BufferUsage = Usage.RenderTargetOutput,
            OutputWindow = hwnd,
            SampleDescription = new SampleDescription(1, 0),
            Windowed = true,
            SwapEffect = SwapEffect.Discard
        };

        var hr = D3D11.D3D11CreateDeviceAndSwapChain(
            null!, DriverType.Hardware, DeviceCreationFlags.None, null!,
            swapDesc, out _swapChain, out _device, out _, out _context);

        if (hr.Failure) return false;

        CreateRenderTarget();
        if (!CreateShaders()) return false;
        CreateConstantBuffer();
        CreateMonitorBuffer();
        CreateZoneBuffer();
        CreateGuideBuffer();
        CreateClusterBuffer();
        CreateGhostBuffer();
        CreateGhostAtlas();
        CreateOutlineBuffer();
        CreateMarkerBuffer();
        CreateAudioBuffer();
        return true;
    }

    private void CreateRenderTarget()
    {
        using var backBuffer = _swapChain!.GetBuffer<ID3D11Texture2D>(0);
        _rtv = _device!.CreateRenderTargetView(backBuffer);
    }

    private bool CreateShaders()
    {
        if (_vsBytecode == null || _psBytecode == null) return false;
        _vertexShader = _device!.CreateVertexShader(_vsBytecode);
        _pixelShader = _device!.CreatePixelShader(_psBytecode);
        return true;
    }

    private void CreateConstantBuffer()
    {
        int cbSize = (Marshal.SizeOf<GridConstants>() + CbAlignmentMask) & ~CbAlignmentMask;
        _constantBuffer = _device!.CreateBuffer(new BufferDescription(
            (uint)cbSize,
            BindFlags.ConstantBuffer,
            ResourceUsage.Dynamic,
            CpuAccessFlags.Write));
    }

    private void CreateMonitorBuffer()
    {
        var desc = new BufferDescription
        {
            ByteWidth = (uint)(MonitorBufferCapacity * MonitorStructBytes),
            BindFlags = BindFlags.ShaderResource,
            Usage = ResourceUsage.Dynamic,
            CPUAccessFlags = CpuAccessFlags.Write,
            MiscFlags = ResourceOptionFlags.BufferStructured,
            StructureByteStride = (uint)MonitorStructBytes
        };
        _monitorBuffer = _device!.CreateBuffer(desc);

        var srvDesc = new ShaderResourceViewDescription
        {
            Format = Format.Unknown,
            ViewDimension = ShaderResourceViewDimension.Buffer,
            Buffer = new BufferShaderResourceView { FirstElement = 0, NumElements = (uint)MonitorBufferCapacity }
        };
        _monitorSrv = _device.CreateShaderResourceView(_monitorBuffer, srvDesc);
    }

    private void CreateZoneBuffer()
    {
        var desc = new BufferDescription
        {
            ByteWidth = (uint)(ZoneBufferCapacity * ZoneStructBytes),
            BindFlags = BindFlags.ShaderResource,
            Usage = ResourceUsage.Dynamic,
            CPUAccessFlags = CpuAccessFlags.Write,
            MiscFlags = ResourceOptionFlags.BufferStructured,
            StructureByteStride = (uint)ZoneStructBytes
        };
        _zoneBuffer = _device!.CreateBuffer(desc);

        var srvDesc = new ShaderResourceViewDescription
        {
            Format = Format.Unknown,
            ViewDimension = ShaderResourceViewDimension.Buffer,
            Buffer = new BufferShaderResourceView { FirstElement = 0, NumElements = (uint)ZoneBufferCapacity }
        };
        _zoneSrv = _device.CreateShaderResourceView(_zoneBuffer, srvDesc);
    }

    private void CreateGuideBuffer()
    {
        _guideBuffer = CreateVisualBuffer(GuideBufferCapacity, out _guideSrv);
    }

    private void CreateClusterBuffer()
    {
        _clusterBuffer = CreateVisualBuffer(ClusterBufferCapacity, out _clusterSrv);
    }

    private void CreateGhostBuffer()
    {
        // GhostData is 5 floats (20 bytes) — not the 16-byte visual stride.
        var buffer = _device!.CreateBuffer(new BufferDescription
        {
            ByteWidth = (uint)(GhostBufferCapacity * GhostStructBytes),
            BindFlags = BindFlags.ShaderResource,
            Usage = ResourceUsage.Dynamic,
            CPUAccessFlags = CpuAccessFlags.Write,
            MiscFlags = ResourceOptionFlags.BufferStructured,
            StructureByteStride = GhostStructBytes
        });
        _ghostSrv = _device.CreateShaderResourceView(buffer, new ShaderResourceViewDescription
        {
            Format = Format.Unknown,
            ViewDimension = ShaderResourceViewDimension.Buffer,
            Buffer = new BufferShaderResourceView { FirstElement = 0, NumElements = (uint)GhostBufferCapacity }
        });
        _ghostBuffer = buffer;
    }

    private void CreateOutlineBuffer()
    {
        _outlineBuffer = CreateVisualBuffer(OutlineBufferCapacity, out _outlineSrv);
    }

    private void CreateAudioBuffer()
    {
        _audioBuffer = CreateVisualBuffer(AudioBufferCapacity, out _audioSrv);
    }

    private void CreateMarkerBuffer()
    {
        // MarkerPointData is 3 floats (12 bytes) — not the 16-byte visual stride.
        var buffer = _device!.CreateBuffer(new BufferDescription
        {
            ByteWidth = (uint)(MarkerBufferCapacity * MarkerStructBytes),
            BindFlags = BindFlags.ShaderResource,
            Usage = ResourceUsage.Dynamic,
            CPUAccessFlags = CpuAccessFlags.Write,
            MiscFlags = ResourceOptionFlags.BufferStructured,
            StructureByteStride = MarkerStructBytes
        });
        _markerSrv = _device.CreateShaderResourceView(buffer, new ShaderResourceViewDescription
        {
            Format = Format.Unknown,
            ViewDimension = ShaderResourceViewDimension.Buffer,
            Buffer = new BufferShaderResourceView { FirstElement = 0, NumElements = (uint)MarkerBufferCapacity }
        });
        _markerBuffer = buffer;
    }

    private void CreateGhostAtlas()
    {
        var desc = new Texture2DDescription
        {
            Width = GhostAtlasWidth,
            Height = GhostAtlasHeight,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.ShaderResource
        };
        _ghostAtlas = _device!.CreateTexture2D(desc);
        _ghostAtlasSrv = _device.CreateShaderResourceView(_ghostAtlas);

        _ghostSampler = _device.CreateSamplerState(new SamplerDescription
        {
            Filter = Filter.MinMagMipLinear,
            AddressU = TextureAddressMode.Clamp,
            AddressV = TextureAddressMode.Clamp,
            AddressW = TextureAddressMode.Clamp,
            MaxLOD = float.MaxValue
        });
    }

    private ID3D11Buffer CreateVisualBuffer(int capacity, out ID3D11ShaderResourceView? srv)
    {
        var buffer = _device!.CreateBuffer(new BufferDescription
        {
            ByteWidth = (uint)(capacity * VisualStructBytes),
            BindFlags = BindFlags.ShaderResource,
            Usage = ResourceUsage.Dynamic,
            CPUAccessFlags = CpuAccessFlags.Write,
            MiscFlags = ResourceOptionFlags.BufferStructured,
            StructureByteStride = (uint)VisualStructBytes
        });
        srv = _device.CreateShaderResourceView(buffer, new ShaderResourceViewDescription
        {
            Format = Format.Unknown,
            ViewDimension = ShaderResourceViewDimension.Buffer,
            Buffer = new BufferShaderResourceView { FirstElement = 0, NumElements = (uint)capacity }
        });
        return buffer;
    }

    public volatile bool DrawGrid = true;

    /// <summary>
    /// Fired on the render thread after each Present. Use for vsync-paced ticks.
    /// </summary>
    public Action? OnFrameTick;

    private float _dpiScale = 1.0f;
    private volatile bool _running;
    private volatile bool _alive = true;
    private volatile bool _renderThreadIdle = true;
    private readonly System.Threading.ManualResetEventSlim _wakeEvent = new(false);
    // Serialises Start/Stop/Dispose against each other. The render loop must
    // never Reset the wake event itself: it does so after leaving the inner
    // loop, which can swallow a Set() from a Start() that raced in, leaving
    // _running true but the thread asleep until the next Start.
    private readonly object _runLock = new();
    private System.Threading.Thread? _renderThread;

    private volatile float _renderCamX, _renderCamY, _renderZoom;
    private float _panAccumX, _panAccumY;

    private volatile float _passOffX, _passOffY;
    private volatile int _isPrimary;
    private readonly float[] _monitors = new float[MonitorBufferCapacity * 4];
    private volatile int _monitorCount;
    private readonly object _monitorsLock = new();

    private readonly float[] _zones = new float[ZoneBufferCapacity * 4];
    private volatile int _zoneCount;
    private readonly object _zonesLock = new();
    private readonly float[] _guides = new float[GuideBufferCapacity * 4];
    private volatile int _guideCount;
    private readonly object _guidesLock = new();
    private readonly float[] _clusters = new float[ClusterBufferCapacity * 4];
    private volatile int _clusterCount;
    private readonly object _clustersLock = new();

    private readonly float[] _ghosts = new float[GhostBufferCapacity * GhostStructFloats];
    private volatile int _ghostCount;
    private readonly object _ghostsLock = new();

    private readonly float[] _outlineRects = new float[OutlineBufferCapacity * 4];
    private volatile int _outlineCount;
    private readonly object _outlinesLock = new();
    private readonly float[] _markerPts = new float[MarkerBufferCapacity * MarkerStructFloats];
    private volatile int _markerCount;
    private readonly object _markersLock = new();

    private readonly float[] _audioRects = new float[AudioBufferCapacity * 4];
    private volatile int _audioCount;
    private readonly object _audioLock = new();

    // Wallpaper (step 8.2): jobs arrive on the UI thread and are applied on
    // the render thread, same pattern as the ghost-card queue. Mode 0 = off,
    // 1 = tiled image, 2 = external pixel shader.
    private enum WallpaperOp { SetTile, SetShader, Clear }

    private readonly object _wallpaperLock = new();
    private readonly Queue<(WallpaperOp Op, byte[]? Data, int Width, int Height, bool Mirror)> _pendingWallpaper = new();
    private volatile int _wallpaperMode;
    private volatile float _tileW = 1, _tileH = 1;

    // Card pixels arrive on the UI thread but the D3D context belongs to the
    // render thread and is not thread-safe, so uploads are queued and drained
    // inside RenderFrame (same pattern as the minimap icon atlas).
    private readonly object _ghostUploadLock = new();
    private readonly Queue<(int Slot, byte[] Pixels)> _pendingGhostCards = new();

    public void SetDpiScale(float scale) => _dpiScale = scale;
    public void ResetClock() => _clock.Restart();

    public void SetScreenLayout(int passOffX, int passOffY, bool isPrimary, System.Drawing.Rectangle[] monitors)
    {
        _passOffX = passOffX;
        _passOffY = passOffY;
        _isPrimary = isPrimary ? 1 : 0;
        int count = Math.Min(monitors.Length, MonitorBufferCapacity);
        lock (_monitorsLock)
        {
            for (int i = 0; i < count; i++)
            {
                _monitors[i * 4 + 0] = monitors[i].X;
                _monitors[i * 4 + 1] = monitors[i].Y;
                _monitors[i * 4 + 2] = monitors[i].Width;
                _monitors[i * 4 + 3] = monitors[i].Height;
            }
            _monitorCount = count;
        }
    }

    /// <summary>
    /// Working Space zone rects in canvas world coordinates, drawn as 1px
    /// green borders. Empty list clears them.
    /// </summary>
    public void SetZones((double X, double Y, double W, double H)[] zones)
    {
        int count = Math.Min(zones.Length, ZoneBufferCapacity);
        lock (_zonesLock)
        {
            for (int i = 0; i < count; i++)
            {
                _zones[i * 4 + 0] = (float)zones[i].X;
                _zones[i * 4 + 1] = (float)zones[i].Y;
                _zones[i * 4 + 2] = (float)(zones[i].X + zones[i].W);
                _zones[i * 4 + 3] = (float)(zones[i].Y + zones[i].H);
            }
            _zoneCount = count;
        }
    }

    public void SetSnapVisuals(
        IReadOnlyList<SnapGuide>? guides,
        IReadOnlyList<WorldRect>? clusterRects)
    {
        int guideCount = Math.Min(guides?.Count ?? 0, GuideBufferCapacity);
        lock (_guidesLock)
        {
            for (int i = 0; i < guideCount; i++)
            {
                var guide = guides![i];
                _guides[i * 4] = (float)guide.Position;
                _guides[i * 4 + 1] = (float)guide.Start;
                _guides[i * 4 + 2] = (float)guide.End;
                _guides[i * 4 + 3] = guide.IsVertical ? 1f : 0f;
            }
            _guideCount = guideCount;
        }

        int clusterCount = Math.Min(clusterRects?.Count ?? 0, ClusterBufferCapacity);
        lock (_clustersLock)
        {
            for (int i = 0; i < clusterCount; i++)
            {
                var rect = clusterRects![i];
                _clusters[i * 4] = (float)rect.X;
                _clusters[i * 4 + 1] = (float)rect.Y;
                _clusters[i * 4 + 2] = (float)(rect.X + rect.W);
                _clusters[i * 4 + 3] = (float)(rect.Y + rect.H);
            }
            _clusterCount = clusterCount;
        }
    }

    /// <summary>
    /// Suspended-window ghost cards in canvas world coordinates. Empty list
    /// clears them. Slots beyond <see cref="GhostBufferCapacity"/> are
    /// dropped; a ghost with slot -1 draws the flat fallback tint.
    /// </summary>
    public void SetGhostVisuals(GhostVisual[]? ghosts)
    {
        int count = Math.Min(ghosts?.Length ?? 0, GhostBufferCapacity);
        lock (_ghostsLock)
        {
            for (int i = 0; i < count; i++)
            {
                var rect = ghosts![i].Rect;
                _ghosts[i * GhostStructFloats + 0] = (float)rect.X;
                _ghosts[i * GhostStructFloats + 1] = (float)rect.Y;
                _ghosts[i * GhostStructFloats + 2] = (float)(rect.X + rect.W);
                _ghosts[i * GhostStructFloats + 3] = (float)(rect.Y + rect.H);
                _ghosts[i * GhostStructFloats + 4] = ghosts[i].Slot;
            }
            _ghostCount = count;
        }
    }

    /// <summary>
    /// Pre-projected overlay markers (step 8.1): monitor outline rects and
    /// bookmark pin / Home crosshair points in pass-local screen pixels —
    /// <see cref="OverlayMarkerProjector"/> has already applied the camera.
    /// Null clears; capacity is clamped. Home (when non-null) is appended
    /// after the pins as kind 1.
    /// </summary>
    public void SetMarkerVisuals(MarkerRect[]? outlines, MarkerPoint[]? pins, MarkerPoint? home)
    {
        int outlineCount = Math.Min(outlines?.Length ?? 0, OutlineBufferCapacity);
        int pinCount = Math.Min(pins?.Length ?? 0, MarkerBufferCapacity);
        int markerCount = Math.Min(pinCount + (home is null ? 0 : 1), MarkerBufferCapacity);
        lock (_outlinesLock)
        {
            for (int i = 0; i < outlineCount; i++)
            {
                _outlineRects[i * 4 + 0] = (float)outlines![i].Left;
                _outlineRects[i * 4 + 1] = (float)outlines[i].Top;
                _outlineRects[i * 4 + 2] = (float)outlines[i].Right;
                _outlineRects[i * 4 + 3] = (float)outlines[i].Bottom;
            }
            _outlineCount = outlineCount;
        }
        lock (_markersLock)
        {
            for (int i = 0; i < pinCount; i++)
            {
                _markerPts[i * MarkerStructFloats + 0] = (float)pins![i].X;
                _markerPts[i * MarkerStructFloats + 1] = (float)pins[i].Y;
                _markerPts[i * MarkerStructFloats + 2] = 0f;
            }
            if (home is not null && pinCount < markerCount)
            {
                _markerPts[pinCount * MarkerStructFloats + 0] = (float)home.Value.X;
                _markerPts[pinCount * MarkerStructFloats + 1] = (float)home.Value.Y;
                _markerPts[pinCount * MarkerStructFloats + 2] = 1f;
            }
            _markerCount = markerCount;
        }
    }

    /// <summary>
    /// World-space rects of windows whose process currently sounds (step 17),
    /// drawn as soft pulsing frames. Empty list clears them; capacity is
    /// clamped.
    /// </summary>
    public void SetAudioVisuals(WorldRect[]? rects)
    {
        int count = Math.Min(rects?.Length ?? 0, AudioBufferCapacity);
        lock (_audioLock)
        {
            for (int i = 0; i < count; i++)
            {
                var rect = rects![i];
                _audioRects[i * 4 + 0] = (float)rect.X;
                _audioRects[i * 4 + 1] = (float)rect.Y;
                _audioRects[i * 4 + 2] = (float)(rect.X + rect.W);
                _audioRects[i * 4 + 3] = (float)(rect.Y + rect.H);
            }
            _audioCount = count;
        }
    }

    /// <summary>
    /// Queue a tiled wallpaper image (BGRA, <paramref name="width"/>x<paramref name="height"/>)
    /// for the background. <paramref name="mirror"/> picks mirror-wrap sampling
    /// (flipped tiles) over plain wrapping. Safe from any thread; applied on
    /// the render thread. Invalid inputs are ignored.
    /// </summary>
    public void SetWallpaperTile(byte[] bgra, int width, int height, bool mirror)
    {
        if (width <= 0 || height <= 0 || bgra.Length < width * height * 4) return;
        lock (_wallpaperLock)
        {
            _pendingWallpaper.Enqueue((WallpaperOp.SetTile, bgra, width, height, mirror));
        }
    }

    /// <summary>
    /// Queue compiled ps_5_0 pixel-shader bytecode to draw the wallpaper
    /// instead of the default pixel shader. Safe from any thread; empty
    /// bytecode and creation failures are ignored (previous state kept).
    /// </summary>
    public void SetWallpaperPixelShader(byte[] bytecode)
    {
        if (bytecode.Length == 0) return;
        lock (_wallpaperLock)
        {
            _pendingWallpaper.Enqueue((WallpaperOp.SetShader, bytecode, 0, 0, false));
        }
    }

    /// <summary>Queue clearing the wallpaper: textures and the external shader go, mode back to 0.</summary>
    public void ClearWallpaper()
    {
        lock (_wallpaperLock)
        {
            _pendingWallpaper.Enqueue((WallpaperOp.Clear, null, 0, 0, false));
        }
    }

    private void DrainWallpaperJobs()
    {
        while (true)
        {
            (WallpaperOp Op, byte[]? Data, int Width, int Height, bool Mirror) job;
            lock (_wallpaperLock)
            {
                if (_pendingWallpaper.Count == 0) return;
                job = _pendingWallpaper.Dequeue();
            }

            switch (job.Op)
            {
                case WallpaperOp.Clear:
                    DisposeWallpaperTexture();
                    DisposeWallpaperShader();
                    _wallpaperMode = 0;
                    break;

                case WallpaperOp.SetTile:
                    if (_device is null || job.Data is null) break;
                    CreateWallpaperTexture(job.Data!, job.Width, job.Height, job.Mirror);
                    if (_wallpaperTex is null || _wallpaperSampler is null) break;
                    _tileW = job.Width;
                    _tileH = job.Height;
                    _wallpaperMode = 1;
                    break;

                case WallpaperOp.SetShader:
                    if (_device is null || job.Data is null || job.Data.Length == 0) break;
                    ID3D11PixelShader? created = null;
                    try { created = _device.CreatePixelShader(job.Data); }
                    catch (Exception) { /* bad bytecode: keep the previous shader */ }
                    if (created is null) break;
                    DisposeWallpaperShader();
                    _wallpaperShader = created;
                    _wallpaperMode = 2;
                    break;
            }
        }
    }

    private void CreateWallpaperTexture(byte[] bgra, int width, int height, bool mirror)
    {
        DisposeWallpaperTexture();

        _wallpaperTex = _device!.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Dynamic,
            BindFlags = BindFlags.ShaderResource,
            CPUAccessFlags = CpuAccessFlags.Write
        });
        if (_wallpaperTex is null) return;
        _wallpaperTexSrv = _device.CreateShaderResourceView(_wallpaperTex);

        TextureAddressMode addressing = mirror
            ? TextureAddressMode.Mirror
            : TextureAddressMode.Wrap;
        _wallpaperSampler = _device.CreateSamplerState(new SamplerDescription
        {
            Filter = Filter.MinMagMipLinear,
            AddressU = addressing,
            AddressV = addressing,
            AddressW = TextureAddressMode.Clamp,
            MaxLOD = float.MaxValue
        });

        var region = new Vortice.Mathematics.Box(0, 0, 0, width, height, 1);
        _context!.UpdateSubresource(bgra, _wallpaperTex!, 0,
            (uint)(width * 4), (uint)(width * height * 4), region);
    }

    private void DisposeWallpaperTexture()
    {
        _wallpaperTexSrv?.Dispose();
        _wallpaperTexSrv = null;
        _wallpaperTex?.Dispose();
        _wallpaperTex = null;
        _wallpaperSampler?.Dispose();
        _wallpaperSampler = null;
    }

    private void DisposeWallpaperShader()
    {
        _wallpaperShader?.Dispose();
        _wallpaperShader = null;
    }

    /// <summary>
    /// Queue a composed card (BGRA, <see cref="GhostCardComposer.CardByteLength"/>
    /// bytes) for atlas <paramref name="slot"/>. Safe to call from any thread;
    /// drained on the render thread. Out-of-range slots and short buffers are
    /// ignored.
    /// </summary>
    public void SetGhostCard(int slot, byte[] bgra)
    {
        if (slot < 0 || slot >= GhostBufferCapacity) return;
        if (bgra.Length < GhostCardBytes) return;
        lock (_ghostUploadLock)
        {
            _pendingGhostCards.Enqueue((slot, bgra));
        }
    }

    private void DrainGhostCards()
    {
        while (true)
        {
            (int Slot, byte[] Pixels) job;
            lock (_ghostUploadLock)
            {
                if (_pendingGhostCards.Count == 0) return;
                job = _pendingGhostCards.Dequeue();
            }

            if (_ghostAtlas == null || job.Pixels.Length < GhostCardBytes) continue;

            int x = (job.Slot % GhostSlotsPerRow) * GhostCardWidth;
            int y = (job.Slot / GhostSlotsPerRow) * GhostCardHeight;
            var region = new Vortice.Mathematics.Box(x, y, 0, x + GhostCardWidth, y + GhostCardHeight, 1);

            _context!.UpdateSubresource(job.Pixels, _ghostAtlas!, 0,
                GhostCardWidth * 4, GhostCardBytes, region);
        }
    }

    public void AccumulatePan(double dx, double dy)
    {
        _panAccumX += (float)dx;
        _panAccumY += (float)dy;
    }

    /// <summary>Render a single frame synchronously (legacy API).</summary>
    public void Render(double camX, double camY, double zoom)
    {
        _renderCamX = (float)camX;
        _renderCamY = (float)camY;
        _renderZoom = (float)zoom;
        RenderFrame();
    }

    /// <summary>Start the render loop (wakes the suspended thread).</summary>
    public void Start(double camX, double camY, double zoom)
    {
        _renderCamX = (float)camX;
        _renderCamY = (float)camY;
        _renderZoom = (float)zoom;
        lock (_runLock)
        {
            _running = true;
            _wakeEvent.Set();
        }
    }


    /// <summary>Update camera for next frame (call from any thread).</summary>
    public void UpdateCamera(double camX, double camY, double zoom)
    {
        _renderCamX = (float)camX;
        _renderCamY = (float)camY;
        _renderZoom = (float)zoom;
    }

    /// <summary>Stop rendering and go back to sleep.</summary>
    public void Stop()
    {
        lock (_runLock)
        {
            _running = false;
            _wakeEvent.Reset();
        }
    }


    /// <summary>Start the background thread (call once after Initialize).</summary>
    public void StartThread()
    {
        _renderThread = new System.Threading.Thread(RenderLoop)
        {
            IsBackground = true,
            Name = "GridRenderer"
        };
        _renderThread.Start();
    }

    private void RenderLoop()
    {
        while (_alive)
        {
            _renderThreadIdle = true;
            _wakeEvent.Wait(); // sleep until Start() signals
            _renderThreadIdle = false;
            _clock.Restart(); // reset time for fade-in blend

            while (_running && _alive)
            {
                RenderFrame();
                // Present(1) inside RenderFrame waits for VSync
            }
            // Stop() owns the Reset — see _runLock.
        }
        _renderThreadIdle = true;
    }

    /// <summary>Resize swap chain. Pauses render thread, resizes, resumes if was running.</summary>
    public void Resize(int width, int height)
    {
        if (_swapChain == null || (_width == width && _height == height)) return;

        bool wasRunning = _running;
        lock (_runLock)
        {
            _running = false;
            _wakeEvent.Reset();
        }

        // Wait for the render thread to finish the current frame and park.
        // Bounded: this runs on the UI thread (WM_DPICHANGED), and a render
        // thread wedged in Present — a monitor pulled mid-DPI-change will do
        // it — must not hang the whole app. On timeout we skip the resize and
        // leave the swap chain at its old size rather than resizing it out
        // from under a thread that is still drawing; resume it on timeout.
        var spin = System.Diagnostics.Stopwatch.StartNew();
        while (!_renderThreadIdle)
        {
            if (spin.ElapsedMilliseconds > RenderThreadJoinTimeoutMs)
            {
                if (wasRunning)
                    Start(_renderCamX, _renderCamY, _renderZoom);
                return;
            }
            System.Threading.Thread.Yield();
        }

        _width = width;
        _height = height;
        _rtv?.Dispose();
        _rtv = null;
        _swapChain.ResizeBuffers(1, (uint)width, (uint)height, Format.R8G8B8A8_UNorm, 0);
        CreateRenderTarget();

        if (wasRunning)
        {
            lock (_runLock)
            {
                _running = true;
                _wakeEvent.Set();
            }
        }
    }


    private void RenderFrame()
    {
        if (_context == null || _swapChain == null) return;

        int guideCount;
        lock (_guidesLock)
        {
            guideCount = _guideCount;
            if (guideCount > 0)
            {
                var mapped = _context.Map(_guideBuffer!, MapMode.WriteDiscard);
                Marshal.Copy(_guides, 0, mapped.DataPointer, guideCount * 4);
                _context.Unmap(_guideBuffer!);
            }
        }

        int clusterCount;
        lock (_clustersLock)
        {
            clusterCount = _clusterCount;
            if (clusterCount > 0)
            {
                var mapped = _context.Map(_clusterBuffer!, MapMode.WriteDiscard);
                Marshal.Copy(_clusters, 0, mapped.DataPointer, clusterCount * 4);
                _context.Unmap(_clusterBuffer!);
            }
        }

        DrainGhostCards();
        DrainWallpaperJobs();

        int ghostCount;
        lock (_ghostsLock)
        {
            ghostCount = _ghostCount;
            if (ghostCount > 0)
            {
                var mapped = _context.Map(_ghostBuffer!, MapMode.WriteDiscard);
                Marshal.Copy(_ghosts, 0, mapped.DataPointer, ghostCount * GhostStructFloats);
                _context.Unmap(_ghostBuffer!);
            }
        }

        int outlineCount;
        lock (_outlinesLock)
        {
            outlineCount = _outlineCount;
            if (outlineCount > 0)
            {
                var mapped = _context.Map(_outlineBuffer!, MapMode.WriteDiscard);
                Marshal.Copy(_outlineRects, 0, mapped.DataPointer, outlineCount * 4);
                _context.Unmap(_outlineBuffer!);
            }
        }

        int markerCount;
        lock (_markersLock)
        {
            markerCount = _markerCount;
            if (markerCount > 0)
            {
                var mapped = _context.Map(_markerBuffer!, MapMode.WriteDiscard);
                Marshal.Copy(_markerPts, 0, mapped.DataPointer, markerCount * MarkerStructFloats);
                _context.Unmap(_markerBuffer!);
            }
        }

        int audioCount;
        lock (_audioLock)
        {
            audioCount = _audioCount;
            if (audioCount > 0)
            {
                var mapped = _context.Map(_audioBuffer!, MapMode.WriteDiscard);
                Marshal.Copy(_audioRects, 0, mapped.DataPointer, audioCount * 4);
                _context.Unmap(_audioBuffer!);
            }
        }

        var cbMapped = _context.Map(_constantBuffer!, MapMode.WriteDiscard);
        var constants = new GridConstants
        {
            CamX = _renderCamX, CamY = _renderCamY,
            Zoom = _renderZoom,
            ScreenW = _width, ScreenH = _height,
            Time = (float)_clock.Elapsed.TotalSeconds,
            DpiScale = _dpiScale,
            PanAccumX = _panAccumX, PanAccumY = _panAccumY,
            PassOffX = _passOffX, PassOffY = _passOffY,
            MonitorCount = _monitorCount,
            IsPrimary = _isPrimary,
            ZoneCount = _zoneCount,
            GuideCount = guideCount,
            ClusterCount = clusterCount,
            DrawGrid = DrawGrid ? 1 : 0,
            GhostCount = ghostCount,
            MarkerCount = markerCount,
            OutlineCount = outlineCount,
            WallpaperMode = _wallpaperMode,
            AudioCount = audioCount,
            TileW = _tileW,
            TileH = _tileH
        };
        Marshal.StructureToPtr(constants, cbMapped.DataPointer, false);
        _context.Unmap(_constantBuffer!);

        if (_monitorCount > 0)
        {
            var mapped = _context.Map(_monitorBuffer!, MapMode.WriteDiscard);
            lock (_monitorsLock)
            {
                Marshal.Copy(_monitors, 0, mapped.DataPointer, _monitorCount * 4);
            }
            _context.Unmap(_monitorBuffer!);
        }

        if (_zoneCount > 0)
        {
            var mapped = _context.Map(_zoneBuffer!, MapMode.WriteDiscard);
            lock (_zonesLock)
            {
                Marshal.Copy(_zones, 0, mapped.DataPointer, _zoneCount * 4);
            }
            _context.Unmap(_zoneBuffer!);
        }

        _context.OMSetRenderTargets(_rtv!);
        _context.RSSetViewport(0, 0, _width, _height);

        if (DrawGrid || guideCount > 0 || clusterCount > 0 || ghostCount > 0 || markerCount > 0 || outlineCount > 0 || audioCount > 0 || _wallpaperMode != 0)
        {
            _context.VSSetShader(_vertexShader);
            _context.PSSetShader(_wallpaperMode == 2 && _wallpaperShader is not null ? _wallpaperShader : _pixelShader);
            _context.PSSetConstantBuffer(0, _constantBuffer);
            _context.PSSetShaderResource(0, _monitorSrv!);
            _context.PSSetShaderResource(1, _zoneSrv!);
            _context.PSSetShaderResource(2, _guideSrv!);
            _context.PSSetShaderResource(3, _clusterSrv!);
            if (ghostCount > 0)
            {
                _context.PSSetShaderResource(4, _ghostSrv!);
                _context.PSSetShaderResource(5, _ghostAtlasSrv!);
                _context.PSSetSampler(0, _ghostSampler!);
            }
            if (outlineCount > 0) _context.PSSetShaderResource(6, _outlineSrv!);
            if (markerCount > 0) _context.PSSetShaderResource(7, _markerSrv!);
            if (audioCount > 0) _context.PSSetShaderResource(9, _audioSrv!);
            if (_wallpaperMode == 1 && _wallpaperTexSrv is not null)
            {
                _context.PSSetShaderResource(8, _wallpaperTexSrv!);
                _context.PSSetSampler(1, _wallpaperSampler!);
            }
            _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
            _context.Draw(FullscreenTriangleVertexCount, 0);
        }
        else
        {
            _context.ClearRenderTargetView(_rtv!, new Vortice.Mathematics.Color4(0, 0, 0, 0));
        }

        _swapChain.Present(VsyncInterval, PresentFlags.None);
        OnFrameTick?.Invoke();
    }

    public void Dispose()
    {
        _alive = false;
        lock (_runLock)
        {
            _running = false;
            _wakeEvent.Set(); // wake to exit
        }

        // Only reclaim anything if the render thread is provably gone. Disposing
        // the wait handle or the D3D objects out from under a thread still inside
        // Wait()/RenderFrame() throws on that thread, and an unhandled exception
        // on a background thread takes the process down — an ugly crash on what
        // should be a clean exit. If it didn't stop, let process teardown do it.
        bool exited = _renderThread == null || _renderThread.Join(RenderThreadJoinTimeoutMs);
        if (!exited) return;

        _wakeEvent.Dispose();

        _rtv?.Dispose();
        _constantBuffer?.Dispose();
        _monitorSrv?.Dispose();
        _monitorBuffer?.Dispose();
        _zoneSrv?.Dispose();
        _zoneBuffer?.Dispose();
        _guideSrv?.Dispose();
        _guideBuffer?.Dispose();
        _clusterSrv?.Dispose();
        _clusterBuffer?.Dispose();
        _ghostSrv?.Dispose();
        _ghostBuffer?.Dispose();
        _ghostAtlasSrv?.Dispose();
        _ghostAtlas?.Dispose();
        _ghostSampler?.Dispose();
        _outlineSrv?.Dispose();
        _outlineBuffer?.Dispose();
        _markerSrv?.Dispose();
        _markerBuffer?.Dispose();
        _audioSrv?.Dispose();
        _audioBuffer?.Dispose();
        DisposeWallpaperTexture();
        DisposeWallpaperShader();
        _pixelShader?.Dispose();
        _vertexShader?.Dispose();
        _swapChain?.Dispose();
        _context?.Dispose();
        _device?.Dispose();
    }
}
