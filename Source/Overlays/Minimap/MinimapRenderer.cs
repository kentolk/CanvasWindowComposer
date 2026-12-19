using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.D3DCompiler;

namespace CanvasDesktop;

/// <summary>
/// D3D11 minimap renderer. UI thread pushes a projected snapshot
/// (<see cref="UpdateSnapshot"/>) and the render thread draws at vsync.
/// No paint work on the UI thread; mirrors <see cref="GridRenderer"/>'s
/// thread + swap-chain structure.
/// </summary>
/// <summary>
/// One window as the minimap needs it: where it sits in the world, and which
/// atlas slot holds its application icon (-1 when we could not read one).
/// </summary>
internal readonly record struct MinimapWindow(WorldRect Rect, int IconSlot, bool Audio = false);

/// <summary>
/// One Working Space zone as the minimap needs it: a world-space rect drawn
/// with a crisp 1px border, brighter when it holds the viewport center.
/// </summary>
internal readonly record struct MinimapZone(double X, double Y, double W, double H, bool Active);

/// <summary>One monitor outline in world space (== virtual-screen coords).</summary>
internal readonly record struct MinimapMonitor(double X, double Y, double W, double H);

/// <summary>One point marker: kind 0 = bookmark dot, kind 1 = Home crosshair.</summary>
internal readonly record struct MinimapMarker(double X, double Y, int Kind);

/// <summary>One suspended-window placeholder rect in world space.</summary>
internal readonly record struct MinimapGhost(double X, double Y, double W, double H);

internal sealed class MinimapRenderer
 : IDisposable
{
    private const int FullscreenTriangleVertexCount = 3;
    private const int VsyncInterval = 1;
    private const int RenderThreadJoinTimeoutMs = 1000;
    private const int CbAlignmentMask = 15;

    // Up to 256 windows shown. Anything past that is dropped silently — a
    // minimap that dense isn't useful anyway.
    private const int WindowBufferCapacity = 32700;
    // float2 mn, float2 mx, float pinned, float iconSlot, float cluster, float audio
    private const int WindowStructBytes = 32;
    private const int WindowStructFloats = WindowStructBytes / 4;

    // Working Space zones: one 1px-bordered rect each.
    private const int ZoneBufferCapacity = WorkingSpaces.SlotCount;
    // float2 mn, float2 mx, float active
    private const int ZoneStructBytes = 20;
    private const int ZoneStructFloats = ZoneStructBytes / 4;

    // Monitor outlines: one 1px-bordered rect each.
    private const int MonitorBufferCapacity = 16;
    // float2 mn, float2 mx
    private const int MonitorStructBytes = 16;
    private const int MonitorStructFloats = MonitorStructBytes / 4;

    // Point markers (bookmarks, Home).
    private const int MarkerBufferCapacity = 32;
    // float2 pos, float kind
    private const int MarkerStructBytes = 12;
    private const int MarkerStructFloats = MarkerStructBytes / 4;

    // Suspended-window placeholder rects.
    private const int GhostBufferCapacity = 64;
    // float2 mn, float2 mx
    private const int GhostStructBytes = 16;
    private const int GhostStructFloats = GhostStructBytes / 4;

    /// <summary>Edge length of one icon in the atlas, in pixels.</summary>
    public const int IconPx = 16;
    private const int IconsPerRow = 16;

    /// <summary>How many distinct application icons the atlas can hold.</summary>
    public const int IconSlotCount = IconsPerRow * IconsPerRow;
    private const int IconAtlasPx = IconPx * IconsPerRow;



    private ID3D11Device? _device;
    private ID3D11DeviceContext? _context;
    private IDXGISwapChain? _swapChain;
    private ID3D11RenderTargetView? _rtv;
    private ID3D11PixelShader? _pixelShader;
    private ID3D11VertexShader? _vertexShader;
    private ID3D11Buffer? _constantBuffer;
    private ID3D11Buffer? _windowsBuffer;
    private ID3D11ShaderResourceView? _windowsSrv;
    private ID3D11Buffer? _zonesBuffer;
    private ID3D11ShaderResourceView? _zonesSrv;
    private ID3D11Buffer? _monitorsBuffer;
    private ID3D11ShaderResourceView? _monitorsSrv;
    private ID3D11Buffer? _markersBuffer;
    private ID3D11ShaderResourceView? _markersSrv;
    private ID3D11Buffer? _ghostsBuffer;
    private ID3D11ShaderResourceView? _ghostsSrv;
    private ID3D11Texture2D? _iconAtlas;
    private ID3D11ShaderResourceView? _iconAtlasSrv;
    private ID3D11SamplerState? _iconSampler;

    private int _width, _height;

    // Pulse phase for the audio dot. Restarted on every wake so the phase is
    // continuous with what the user last saw instead of jumping after a long
    // hidden stretch (float seconds lose precision fast).
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();

    [StructLayout(LayoutKind.Sequential)]
    private struct MinimapConstants
    {
        public float ScreenW, ScreenH;
        public float MapOriginX, MapOriginY;
        public float MapW, MapH;
        public int WindowCount;   // 24
        public int MonitorCount;  // 28
        public int ZoneCount;     // 32
        public int MarkerCount;   // 36
        public int GhostCount;    // 40
        public float Time;        // 44 — pulse phase for the audio dot
        // HLSL packs float4 viewportRect at offset 48 (16-byte alignment after
        // the 48 bytes of scalars); C# sequential layout would place it at 48.
        public float ViewportMinX, ViewportMinY, ViewportMaxX, ViewportMaxY;
    }

    private static byte[]? _vsBytecode;
    private static byte[]? _psBytecode;

    public static bool CompileShaders()
    {
        Compiler.Compile(ShaderSource, "VSMain", "", "vs_5_0", out var vsBlob, out var vsErr);
        if (vsBlob == null) { vsErr?.Dispose(); return false; }

        Compiler.Compile(ShaderSource, "PSMain", "", "ps_5_0", out var psBlob, out var psErr);
        if (psBlob == null) { vsBlob.Dispose(); psErr?.Dispose(); return false; }

        _vsBytecode = vsBlob.AsSpan().ToArray();
        _psBytecode = psBlob.AsSpan().ToArray();

        vsBlob.Dispose();
        psBlob.Dispose();
        return true;
    }

    private const string ShaderSource = @"
cbuffer MinimapCB : register(b0)
{
    float screenW;
    float screenH;
    float mapOriginX;
    float mapOriginY;
    float mapW;
    float mapH;
    int windowCount;   // offset 24
    int monitorCount;  // offset 28
    int zoneCount;     // offset 32
    int markerCount;   // offset 36
    int ghostCount;    // offset 40
    float time;        // offset 44 — pulse phase for the audio dot
    float4 viewportRect; // minX, minY, maxX, maxY in map-local pixels (offset 48)
};

struct MapRect
{
    float2 mn;
    float2 mx;
    float  pinned;
    float  iconSlot; // index into the icon atlas, negative when unknown
    float  cluster;  // 1 while the window is a member of the active drag cluster
    float  audio;    // 1 while the window's process sounds (step 17)
};

struct MapZone
{
    float2 mn;
    float2 mx;
    float  active; // 1 when this zone holds the viewport center
};

struct MapMonitor
{
    float2 mn;
    float2 mx;
};

struct MapMarker
{
    float2 pos;
    float  kind; // 0 = bookmark dot, 1 = Home crosshair
};

struct MapGhost
{
    float2 mn;
    float2 mx;
};

StructuredBuffer<MapRect> windows : register(t0);
StructuredBuffer<MapZone> zones : register(t2);
StructuredBuffer<MapMonitor> monitors : register(t3);
StructuredBuffer<MapMarker> markers : register(t4);
StructuredBuffer<MapGhost> ghosts : register(t5);

Texture2D iconAtlas : register(t1);
SamplerState iconSampler : register(s0);

static const float ICON_PX = 16.0;
static const float ICONS_PER_ROW = 16.0;
static const float ATLAS_PX = 256.0;

// Sample one atlas slot. `t` is 0..1 within the icon; inset by half a texel so
// bilinear filtering cannot bleed a neighbouring slot in at the edges.
float4 sampleIcon(float slot, float2 t)
{
    float2 inset = clamp(t, 0.5 / ICON_PX, 1.0 - 0.5 / ICON_PX);
    float col = fmod(slot, ICONS_PER_ROW);
    float row = floor(slot / ICONS_PER_ROW);
    float2 uv = (float2(col, row) + inset) * (ICON_PX / ATLAS_PX);
    return iconAtlas.SampleLevel(iconSampler, uv, 0);
}


struct VSOut
{
    float4 pos : SV_Position;
    float2 uv  : TEXCOORD0;
};

VSOut VSMain(uint id : SV_VertexID)
{
    VSOut o;
    o.uv = float2((id << 1) & 2, id & 2);
    o.pos = float4(o.uv * 2.0 - 1.0, 0.0, 1.0);
    o.pos.y = -o.pos.y;
    return o;
}

// Signed distance from p to a rounded rect [mn, mx] with corner radius r.
// Negative inside, positive outside, zero on the edge.
float sdfRoundedRect(float2 p, float2 mn, float2 mx, float r)
{
    float2 halfSize = (mx - mn) * 0.5;
    float2 center = (mx + mn) * 0.5;
    // Clamp radius to the smaller half-extent so small rects don't invert.
    r = min(r, min(halfSize.x, halfSize.y));
    float2 q = abs(p - center) - halfSize + r;
    return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r;
}

float4 PSMain(VSOut input) : SV_Target
{
    float2 screenPos = input.uv * float2(screenW, screenH);
    float2 mapPos = screenPos - float2(mapOriginX, mapOriginY);
    float2 mapSize = float2(mapW, mapH);

    bool insideMap = mapPos.x >= 0 && mapPos.y >= 0 && mapPos.x <= mapSize.x && mapPos.y <= mapSize.y;

    float3 color = float3(0.118, 0.118, 0.118);
    if (insideMap)
    {
        color = float3(0.078, 0.078, 0.078);

        // Windows are iterated topmost-first (matching canvas z-order). First
        // window containing the pixel wins — higher windows visually occlude
        // the ones below.
        const float cornerRadius = 2.5;
        float3 winFill = float3(0.31, 0.63, 1.0) * 0.55;
        float3 winEdge = float3(0.39, 0.71, 1.0);
        // Pinned windows are screen-fixed and no longer move with the canvas.
        // Red so that state is obvious at a glance rather than something you
        // discover by wondering why one window refuses to move.
        float3 pinFill = float3(1.0, 0.32, 0.32) * 0.55;
        float3 pinEdge = float3(1.0, 0.45, 0.42);
        // Active drag-cluster members get a bright amber treatment so a
        // multi-window drag is obvious on the map, not just on screen.
        float3 clusterFill = float3(1.0, 0.84, 0.35) * 0.65;
        float3 clusterEdge = float3(1.0, 0.93, 0.60);
        for (int i = 0; i < windowCount; i++)
        {
            MapRect w = windows[i];
            float sd = sdfRoundedRect(mapPos, w.mn, w.mx, cornerRadius);
            if (sd >= 0.5) continue; // fully outside this window (with AA margin)
            float f = 1.0 - smoothstep(-0.5, 0.5, sd);
            float e = 1.0 - smoothstep(0.0, 1.5, abs(sd + 0.75));
            float3 fill = w.cluster > 0.5 ? clusterFill
                        : (w.pinned > 0.5 ? pinFill : winFill);
            float3 edge = w.cluster > 0.5 ? clusterEdge
                        : (w.pinned > 0.5 ? pinEdge : winEdge);
            color = lerp(color, lerp(fill, edge, e), f);

            // App icon, centred. Below ~10px of window there is no room for it
            // to read as anything, so it is skipped rather than drawn as mush.
            float2 sz = w.mx - w.mn;
            float shortest = min(sz.x, sz.y);
            if (w.iconSlot >= 0.0 && shortest >= 10.0)
            {
                float box = clamp(shortest * 0.55, 8.0, 20.0);
                float2 ctr = (w.mn + w.mx) * 0.5;
                float2 bmn = ctr - box * 0.5;
                if (mapPos.x >= bmn.x && mapPos.x <= bmn.x + box &&
                    mapPos.y >= bmn.y && mapPos.y <= bmn.y + box)
                {
                    float4 icon = sampleIcon(w.iconSlot, (mapPos - bmn) / box);
                    color = lerp(color, icon.rgb, icon.a);
                }
            }

            // Audio highlight (step 17): pulsing dot in the top-right corner
            // of the winning window while its process sounds.
            if (w.audio > 0.5)
            {
                float pulse = 0.5 + 0.5 * sin(time * 5.0);
                float2 bpos = float2(w.mx.x - 7.0, w.mn.y + 7.0);
                float bd = length(mapPos - bpos);
                float dot = 1.0 - smoothstep(1.5, 2.5 + 1.5 * pulse, bd);
                color = lerp(color, float3(0.45, 1.0, 0.55), dot * (0.55 + 0.45 * pulse));
            }
            break;


        }

        // Suspended-window placeholders: dim dashed outline. The dash phase
        // runs along the diagonal so the pattern reads on every edge.
        float3 ghostEdge = float3(0.62, 0.62, 0.68);
        for (int g = 0; g < ghostCount; g++)
        {
            MapGhost gh = ghosts[g];
            float sd = sdfRoundedRect(mapPos, gh.mn, gh.mx, 0.0);
            if (abs(sd) < 0.5)
            {
                float dash = step(0.5, frac((mapPos.x + mapPos.y) * 0.12));
                color = lerp(color, ghostEdge, dash * 0.8);
            }
        }

        // Working Space zone borders: crisp 1px lines. The CPU snaps each
        // rect's edges to half-pixel centers, so the |sd| < 0.5 band lands
        // on exactly one pixel row/column with no anti-aliasing blur.
        float3 zoneEdge = float3(0.30, 0.80, 0.40);
        float3 zoneEdgeActive = float3(0.55, 1.00, 0.60);
        for (int z = 0; z < zoneCount; z++)
        {
            MapZone zone = zones[z];
            float sd = sdfRoundedRect(mapPos, zone.mn, zone.mx, 0.0);
            if (abs(sd) < 0.5)
                color = zone.active > 0.5 ? zoneEdgeActive : zoneEdge;
        }

        // Monitor outlines: crisp 1px lines, same half-pixel snapping.
        float3 monitorEdge = float3(0.48, 0.55, 0.68);
        for (int m = 0; m < monitorCount; m++)
        {
            MapMonitor mon = monitors[m];
            float sd = sdfRoundedRect(mapPos, mon.mn, mon.mx, 0.0);
            if (abs(sd) < 0.5)
                color = monitorEdge;
        }

        // Bookmark dots (amber) and the Home crosshair (cyan).
        for (int k = 0; k < markerCount; k++)
        {
            MapMarker mk = markers[k];
            float2 d = mapPos - mk.pos;
            if (mk.kind < 0.5)
            {
                if (length(d) < 3.0)
                    color = float3(1.0, 0.76, 0.25);
            }
            else if (length(d) < 2.5 ||
                     (abs(d.x) < 0.75 && abs(d.y) < 5.0) ||
                     (abs(d.y) < 0.75 && abs(d.x) < 5.0))
            {
                color = float3(0.35, 0.85, 1.0);
            }
        }

        // Viewport outline (sharp corners).
        float2 vmn = viewportRect.xy;
        float2 vmx = viewportRect.zw;
        if (mapPos.x >= vmn.x && mapPos.y >= vmn.y &&
            mapPos.x <= vmx.x && mapPos.y <= vmx.y)
        {
            float2 dMn = mapPos - vmn;
            float2 dMx = vmx - mapPos;
            float d = min(min(dMn.x, dMx.x), min(dMn.y, dMx.y));
            if (d < 1.5) color = float3(0.35, 1.00, 0.45);
        }

        // Inner border.
        float2 dMnB = mapPos;
        float2 dMxB = mapSize - mapPos;
        float dB = min(min(dMnB.x, dMxB.x), min(dMnB.y, dMxB.y));
        if (dB < 1.0) color = float3(0.5, 0.5, 0.5);
    }

    return float4(color, 1.0);
}
";

    public bool Initialize(IntPtr hwnd, int width, int height, int mapOriginX, int mapOriginY, int mapW, int mapH)
    {
        _width = width;
        _height = height;
        _mapOriginX = mapOriginX;
        _mapOriginY = mapOriginY;
        _mapW = mapW;
        _mapH = mapH;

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
        CreateWindowsBuffer();
        CreateZonesBuffer();
        CreateOverlayBuffers();
        CreateIconAtlas();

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
        _pixelShader = _device.CreatePixelShader(_psBytecode);
        return true;
    }

    private void CreateConstantBuffer()
    {
        int cbSize = (Marshal.SizeOf<MinimapConstants>() + CbAlignmentMask) & ~CbAlignmentMask;
        _constantBuffer = _device!.CreateBuffer(new BufferDescription(
            (uint)cbSize,
            BindFlags.ConstantBuffer,
            ResourceUsage.Dynamic,
            CpuAccessFlags.Write));
    }

    private static (ID3D11Buffer Buffer, ID3D11ShaderResourceView Srv) CreateStructuredBuffer(
        ID3D11Device device, int capacity, int strideBytes)
    {
        var buffer = device.CreateBuffer(new BufferDescription
        {
            ByteWidth = (uint)(capacity * strideBytes),
            BindFlags = BindFlags.ShaderResource,
            Usage = ResourceUsage.Dynamic,
            CPUAccessFlags = CpuAccessFlags.Write,
            MiscFlags = ResourceOptionFlags.BufferStructured,
            StructureByteStride = (uint)strideBytes
        });
        var srv = device.CreateShaderResourceView(buffer, new ShaderResourceViewDescription
        {
            Format = Format.Unknown,
            ViewDimension = ShaderResourceViewDimension.Buffer,
            Buffer = new BufferShaderResourceView { FirstElement = 0, NumElements = (uint)capacity }
        });
        return (buffer, srv);
    }

    private void CreateWindowsBuffer()
        => (_windowsBuffer, _windowsSrv) = CreateStructuredBuffer(
            _device!, WindowBufferCapacity, WindowStructBytes);

    private void CreateZonesBuffer()
        => (_zonesBuffer, _zonesSrv) = CreateStructuredBuffer(
            _device!, ZoneBufferCapacity, ZoneStructBytes);

    private void CreateOverlayBuffers()
    {
        (_monitorsBuffer, _monitorsSrv) = CreateStructuredBuffer(
            _device!, MonitorBufferCapacity, MonitorStructBytes);
        (_markersBuffer, _markersSrv) = CreateStructuredBuffer(
            _device!, MarkerBufferCapacity, MarkerStructBytes);
        (_ghostsBuffer, _ghostsSrv) = CreateStructuredBuffer(
            _device!, GhostBufferCapacity, GhostStructBytes);
    }

    private void CreateIconAtlas()
    {
        var desc = new Texture2DDescription
        {
            Width = IconAtlasPx,
            Height = IconAtlasPx,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.ShaderResource
        };
        _iconAtlas = _device!.CreateTexture2D(desc);
        _iconAtlasSrv = _device.CreateShaderResourceView(_iconAtlas);

        _iconSampler = _device.CreateSamplerState(new SamplerDescription
        {
            Filter = Filter.MinMagMipLinear,
            AddressU = TextureAddressMode.Clamp,
            AddressV = TextureAddressMode.Clamp,
            AddressW = TextureAddressMode.Clamp,
            MaxLOD = float.MaxValue
        });
    }

    // Icon pixels arrive on the UI thread but the D3D context belongs to the
    // render thread and is not thread-safe, so uploads are queued and drained
    // inside RenderFrame.
    private readonly object _iconQueueLock = new();
    private readonly Queue<(int Slot, byte[] Pixels)> _pendingIcons = new();

    /// <summary>Queue an icon for <paramref name="slot"/>. Safe to call from any thread.</summary>
    public void SetIcon(int slot, byte[] bgra)
    {
        if (slot < 0 || slot >= IconSlotCount) return;
        if (bgra.Length < IconPx * IconPx * 4) return;
        lock (_iconQueueLock)
        {
            _pendingIcons.Enqueue((slot, bgra));
        }
    }

    private void DrainIconUploads()
    {
        while (true)
        {
            (int Slot, byte[] Pixels) job;
            lock (_iconQueueLock)
            {
                if (_pendingIcons.Count == 0) return;
                job = _pendingIcons.Dequeue();
            }

            int x = (job.Slot % IconsPerRow) * IconPx;
            int y = (job.Slot / IconsPerRow) * IconPx;
            var region = new Vortice.Mathematics.Box(x, y, 0, x + IconPx, y + IconPx, 1);

            _context!.UpdateSubresource(job.Pixels, _iconAtlas!, 0,
                IconPx * 4, IconPx * IconPx * 4, region);

        }
    }


    public Action? OnFrameTick;

    private volatile bool _running;
    private volatile bool _alive = true;
    private volatile bool _renderThreadIdle = true;
    private readonly System.Threading.ManualResetEventSlim _wakeEvent = new(false);
    private readonly object _runLock = new();
    private System.Threading.Thread? _renderThread;

    // Fixed from Initialize. Set once before any render, so no volatile.
    private int _mapOriginX, _mapOriginY, _mapW, _mapH;

    // Shader-facing state (UI thread writes, render thread reads).
    private volatile float _vpMinX, _vpMinY, _vpMaxX, _vpMaxY;
    private readonly float[] _windowRects = new float[WindowBufferCapacity * WindowStructFloats];

    private volatile int _windowCount;
    private readonly object _windowsLock = new();

    private volatile int _zoneCount;
    private readonly float[] _zoneRects = new float[ZoneBufferCapacity * ZoneStructFloats];
    private readonly object _zonesLock = new();

    private volatile int _monitorCount;
    private readonly float[] _monitorRects = new float[MonitorBufferCapacity * MonitorStructFloats];
    private readonly object _monitorsLock = new();

    private volatile int _markerCount;
    private readonly float[] _markerRects = new float[MarkerBufferCapacity * MarkerStructFloats];
    private readonly object _markersLock = new();

    private volatile int _ghostCount;
    private readonly float[] _ghostRects = new float[GhostBufferCapacity * GhostStructFloats];
    private readonly object _ghostsLock = new();

    // Scratch for the frame's extra rects (monitors + ghosts), refilled per snapshot.
    private readonly List<(double x, double y, double w, double h)> _frameExtras = new();

    /// <summary>
    /// Project the canvas into map-pixel rects and hand them to the renderer.
    /// Called from the UI thread; the render thread picks up the new data on
    /// the next vsync. <paramref name="windows"/> should be topmost-first so
    /// the shader's first-hit wins matches OS z-order. All projections run
    /// through <see cref="MinimapMapTransform"/> so the interactive overlay's
    /// hit-testing uses the exact same mapping.
    /// </summary>
    public void UpdateSnapshot(
        IReadOnlyList<MinimapWindow> windows,
        IReadOnlyList<MinimapZone>? zones,
        (double minX, double minY, double maxX, double maxY)? extents,
        (double x, double y, double w, double h) viewport,
        IReadOnlyList<MinimapMonitor>? monitors = null,
        IReadOnlyList<MinimapMarker>? markers = null,
        IReadOnlyList<MinimapGhost>? ghosts = null,
        IReadOnlyList<WorldRect>? clusterRects = null,
        double extentsPadding = 0.10,
        int minRectSizePx = 2)
    {
        // Frame = extents U viewport U monitors U ghosts, padded. If there are
        // no windows yet, viewport alone defines the frame. Monitors and ghosts
        // join the frame so their marks never fall outside the map area;
        // bookmark/Home markers stay pure point hints and do not stretch it.
        _frameExtras.Clear();
        if (monitors != null)
            foreach (var m in monitors)
                _frameExtras.Add((m.X, m.Y, m.W, m.H));
        if (ghosts != null)
            foreach (var g in ghosts)
                _frameExtras.Add((g.X, g.Y, g.W, g.H));

        if (!MinimapMapTransform.TryCreate(
                viewport, extents,
                _frameExtras.Count > 0 ? _frameExtras : null,
                _mapW, _mapH,
                out MinimapMapTransform t, extentsPadding))
        {
            _windowCount = 0;
            _zoneCount = 0;
            _monitorCount = 0;
            _markerCount = 0;
            _ghostCount = 0;
            return;
        }

        var (vpMinX, vpMinY) = t.ToMap(viewport.x, viewport.y);
        var (vpMaxX, vpMaxY) = t.ToMap(viewport.x + viewport.w, viewport.y + viewport.h);
        _vpMinX = (float)vpMinX;
        _vpMinY = (float)vpMinY;
        _vpMaxX = (float)vpMaxX;
        _vpMaxY = (float)vpMaxY;

        lock (_windowsLock)
        {
            int count = 0;
            foreach (var entry in windows)
            {
                if (count >= WindowBufferCapacity) break;
                var w = entry.Rect;
                if (w.State != WindowState.Normal) continue;

                var (mnXd, mnYd, mxXd, mxYd) = t.ToMapRect(w.X, w.Y, w.W, w.H);
                float mnX = (float)mnXd;
                float mnY = (float)mnYd;
                float mxX = (float)mxXd;
                float mxY = (float)mxYd;

                if (mxX - mnX < minRectSizePx) mxX = mnX + minRectSizePx;
                if (mxY - mnY < minRectSizePx) mxY = mnY + minRectSizePx;

                int o = count * WindowStructFloats;
                _windowRects[o]     = mnX;
                _windowRects[o + 1] = mnY;
                _windowRects[o + 2] = mxX;
                _windowRects[o + 3] = mxY;
                _windowRects[o + 4] = w.PinnedToScreen ? 1f : 0f;
                _windowRects[o + 5] = entry.IconSlot;
                _windowRects[o + 6] = MinimapMapTransform.IsInCluster(w, clusterRects) ? 1f : 0f;
                _windowRects[o + 7] = entry.Audio ? 1f : 0f;
                count++;

            }
            _windowCount = count;
        }

        lock (_zonesLock)
        {
            int count = 0;
            if (zones != null)
            {
                foreach (var z in zones)
                {
                    if (count >= ZoneBufferCapacity) break;

                    // Snap edges to half-pixel centers: pixel centers sit at
                    // integer+0.5, so a border snapped here renders as a crisp
                    // 1px line instead of a blurred 2px one.
                    var (zmnX, zmnY) = t.ToMap(z.X, z.Y);
                    var (zmxX, zmxY) = t.ToMap(z.X + z.W, z.Y + z.H);
                    int o = count * ZoneStructFloats;
                    _zoneRects[o]     = (float)(Math.Floor(zmnX) + 0.5);
                    _zoneRects[o + 1] = (float)(Math.Floor(zmnY) + 0.5);
                    _zoneRects[o + 2] = (float)(Math.Floor(zmxX) + 0.5);
                    _zoneRects[o + 3] = (float)(Math.Floor(zmxY) + 0.5);
                    _zoneRects[o + 4] = z.Active ? 1f : 0f;
                    count++;
                }
            }
            _zoneCount = count;
        }

        lock (_monitorsLock)
        {
            int count = 0;
            if (monitors != null)
            {
                foreach (var m in monitors)
                {
                    if (count >= MonitorBufferCapacity) break;
                    var (mnX, mnY) = t.ToMap(m.X, m.Y);
                    var (mxX, mxY) = t.ToMap(m.X + m.W, m.Y + m.H);
                    int o = count * MonitorStructFloats;
                    _monitorRects[o]     = (float)(Math.Floor(mnX) + 0.5);
                    _monitorRects[o + 1] = (float)(Math.Floor(mnY) + 0.5);
                    _monitorRects[o + 2] = (float)(Math.Floor(mxX) + 0.5);
                    _monitorRects[o + 3] = (float)(Math.Floor(mxY) + 0.5);
                    count++;
                }
            }
            _monitorCount = count;
        }

        lock (_markersLock)
        {
            int count = 0;
            if (markers != null)
            {
                foreach (var mk in markers)
                {
                    if (count >= MarkerBufferCapacity) break;
                    var (mx, my) = t.ToMap(mk.X, mk.Y);
                    int o = count * MarkerStructFloats;
                    _markerRects[o]     = (float)mx;
                    _markerRects[o + 1] = (float)my;
                    _markerRects[o + 2] = mk.Kind;
                    count++;
                }
            }
            _markerCount = count;
        }

        lock (_ghostsLock)
        {
            int count = 0;
            if (ghosts != null)
            {
                foreach (var g in ghosts)
                {
                    if (count >= GhostBufferCapacity) break;
                    var (mnX, mnY) = t.ToMap(g.X, g.Y);
                    var (mxX, mxY) = t.ToMap(g.X + g.W, g.Y + g.H);
                    int o = count * GhostStructFloats;
                    _ghostRects[o]     = (float)(Math.Floor(mnX) + 0.5);
                    _ghostRects[o + 1] = (float)(Math.Floor(mnY) + 0.5);
                    _ghostRects[o + 2] = (float)(Math.Floor(mxX) + 0.5);
                    _ghostRects[o + 3] = (float)(Math.Floor(mxY) + 0.5);
                    count++;
                }
            }
            _ghostCount = count;
        }
    }

    public void Start()
    {
        _clock.Restart();
        lock (_runLock)
        {
            if (!_alive) return;
            _running = true;
            _wakeEvent.Set();
        }
    }

    public void Stop()
    {
        lock (_runLock)
        {
            if (!_alive) return;
            _running = false;
            _wakeEvent.Reset();
        }
    }

    public void StartThread()
    {
        _renderThread = new System.Threading.Thread(RenderLoop)
        {
            IsBackground = true,
            Name = "MinimapRenderer"
        };
        _renderThread.Start();
    }

    private void RenderLoop()
    {
        while (_alive)
        {
            _renderThreadIdle = true;
            _wakeEvent.Wait();
            _renderThreadIdle = false;

            while (_running && _alive)
            {
                RenderFrame();
            }
        }
        _renderThreadIdle = true;
    }

    public void Resize(int width, int height)
    {
        if (_swapChain == null || (_width == width && _height == height)) return;

        bool wasRunning;
        lock (_runLock)
        {
            wasRunning = _running;
            _running = false;
            _wakeEvent.Reset();
        }

        var spin = System.Diagnostics.Stopwatch.StartNew();
        while (!_renderThreadIdle)
        {
            if (spin.ElapsedMilliseconds > RenderThreadJoinTimeoutMs)
            {
                if (wasRunning) Start();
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

        if (wasRunning) Start();
    }

    private void RenderFrame()
    {
        if (_context == null || _swapChain == null) return;

        var cbMapped = _context.Map(_constantBuffer!, MapMode.WriteDiscard);
        var constants = new MinimapConstants
        {
            ScreenW = _width,
            ScreenH = _height,
            MapOriginX = _mapOriginX,
            MapOriginY = _mapOriginY,
            MapW = _mapW,
            MapH = _mapH,
            WindowCount = _windowCount,
            MonitorCount = _monitorCount,
            ZoneCount = _zoneCount,
            MarkerCount = _markerCount,
            GhostCount = _ghostCount,
            Time = (float)_clock.Elapsed.TotalSeconds,
            ViewportMinX = _vpMinX,
            ViewportMinY = _vpMinY,
            ViewportMaxX = _vpMaxX,
            ViewportMaxY = _vpMaxY
        };
        Marshal.StructureToPtr(constants, cbMapped.DataPointer, false);
        _context.Unmap(_constantBuffer!);

        if (_windowCount > 0)
        {
            var mapped = _context.Map(_windowsBuffer!, MapMode.WriteDiscard);
            lock (_windowsLock)
            {
                Marshal.Copy(_windowRects, 0, mapped.DataPointer, _windowCount * WindowStructFloats);

            }
            _context.Unmap(_windowsBuffer!);
        }

        if (_zoneCount > 0)
        {
            var mapped = _context.Map(_zonesBuffer!, MapMode.WriteDiscard);
            lock (_zonesLock)
            {
                Marshal.Copy(_zoneRects, 0, mapped.DataPointer, _zoneCount * ZoneStructFloats);
            }
            _context.Unmap(_zonesBuffer!);
        }

        if (_monitorCount > 0)
        {
            var mapped = _context.Map(_monitorsBuffer!, MapMode.WriteDiscard);
            lock (_monitorsLock)
            {
                Marshal.Copy(_monitorRects, 0, mapped.DataPointer, _monitorCount * MonitorStructFloats);
            }
            _context.Unmap(_monitorsBuffer!);
        }

        if (_markerCount > 0)
        {
            var mapped = _context.Map(_markersBuffer!, MapMode.WriteDiscard);
            lock (_markersLock)
            {
                Marshal.Copy(_markerRects, 0, mapped.DataPointer, _markerCount * MarkerStructFloats);
            }
            _context.Unmap(_markersBuffer!);
        }

        if (_ghostCount > 0)
        {
            var mapped = _context.Map(_ghostsBuffer!, MapMode.WriteDiscard);
            lock (_ghostsLock)
            {
                Marshal.Copy(_ghostRects, 0, mapped.DataPointer, _ghostCount * GhostStructFloats);
            }
            _context.Unmap(_ghostsBuffer!);
        }

        DrainIconUploads();

        _context.OMSetRenderTargets(_rtv!);

        _context.RSSetViewport(0, 0, _width, _height);

        _context.VSSetShader(_vertexShader);
        _context.PSSetShader(_pixelShader);
        _context.PSSetConstantBuffer(0, _constantBuffer);
        _context.PSSetShaderResource(0, _windowsSrv!);
        _context.PSSetShaderResource(1, _iconAtlasSrv!);
        _context.PSSetShaderResource(2, _zonesSrv!);
        _context.PSSetShaderResource(3, _monitorsSrv!);
        _context.PSSetShaderResource(4, _markersSrv!);
        _context.PSSetShaderResource(5, _ghostsSrv!);
        _context.PSSetSampler(0, _iconSampler!);

        _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        _context.Draw(FullscreenTriangleVertexCount, 0);

        _swapChain.Present(VsyncInterval, PresentFlags.None);
        OnFrameTick?.Invoke();
    }

    public void Dispose()
    {
        lock (_runLock)
        {
            _alive = false;
            _running = false;
            _wakeEvent.Set();
        }

        // Only reclaim once the render thread is provably gone: disposing these
        // underneath a thread still inside RenderFrame throws on that thread,
        // and an unhandled background exception takes the process down.
        if (_renderThread != null && !_renderThread.Join(RenderThreadJoinTimeoutMs))
            return;

        _wakeEvent.Dispose();

        _rtv?.Dispose();
        _constantBuffer?.Dispose();
        _iconSampler?.Dispose();
        _iconAtlasSrv?.Dispose();
        _iconAtlas?.Dispose();
        _windowsSrv?.Dispose();
        _windowsBuffer?.Dispose();
        _zonesSrv?.Dispose();
        _zonesBuffer?.Dispose();
        _monitorsSrv?.Dispose();
        _monitorsBuffer?.Dispose();
        _markersSrv?.Dispose();
        _markersBuffer?.Dispose();
        _ghostsSrv?.Dispose();
        _ghostsBuffer?.Dispose();

        _pixelShader?.Dispose();
        _vertexShader?.Dispose();
        _swapChain?.Dispose();
        _context?.Dispose();
        _device?.Dispose();
    }
}
