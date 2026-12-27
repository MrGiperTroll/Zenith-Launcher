using System;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace ZenithLauncher.Controls;

/// <summary>
/// Pure-C# interactive 3D Minecraft character renderer (head, torso, arms, legs, outer layers,
/// cape and elytra preview) drawn into a WriteableBitmap with perspective-correct nearest-neighbor UVs.
/// </summary>
public sealed class MinecraftSkin3DControl : Control
{
    public static readonly StyledProperty<byte[]?> SkinBytesProperty =
        AvaloniaProperty.Register<MinecraftSkin3DControl, byte[]?>(nameof(SkinBytes));

    public static readonly StyledProperty<byte[]?> CapeBytesProperty =
        AvaloniaProperty.Register<MinecraftSkin3DControl, byte[]?>(nameof(CapeBytes));

    public static readonly StyledProperty<bool> IsSlimProperty =
        AvaloniaProperty.Register<MinecraftSkin3DControl, bool>(nameof(IsSlim));

    public static readonly StyledProperty<bool> ShowElytraProperty =
        AvaloniaProperty.Register<MinecraftSkin3DControl, bool>(nameof(ShowElytra));

    public static readonly StyledProperty<IBrush?> CheckerBrushAProperty =
        AvaloniaProperty.Register<MinecraftSkin3DControl, IBrush?>(nameof(CheckerBrushA));

    public static readonly StyledProperty<IBrush?> CheckerBrushBProperty =
        AvaloniaProperty.Register<MinecraftSkin3DControl, IBrush?>(nameof(CheckerBrushB));

    public byte[]? SkinBytes { get => GetValue(SkinBytesProperty); set => SetValue(SkinBytesProperty, value); }
    public byte[]? CapeBytes { get => GetValue(CapeBytesProperty); set => SetValue(CapeBytesProperty, value); }
    public bool IsSlim { get => GetValue(IsSlimProperty); set => SetValue(IsSlimProperty, value); }
    public bool ShowElytra { get => GetValue(ShowElytraProperty); set => SetValue(ShowElytraProperty, value); }
    public IBrush? CheckerBrushA { get => GetValue(CheckerBrushAProperty); set => SetValue(CheckerBrushAProperty, value); }
    public IBrush? CheckerBrushB { get => GetValue(CheckerBrushBProperty); set => SetValue(CheckerBrushBProperty, value); }

    private sealed record RgbaTexture(int Width, int Height, uint[] PixelsBgra);

    private RgbaTexture? _skinTex;
    private RgbaTexture? _capeTex;
    private WriteableBitmap? _frame;
    private int _frameW;
    private int _frameH;
    private float[] _zBuf = [];
    private int[] _colorBuf = [];

    private double _yawDeg = 22.0;
    private double _pitchDeg = 8.0;
    private double _zoom = 1.0;
    private bool _dragging;
    private Point _lastPointer;

    static MinecraftSkin3DControl()
    {
        AffectsRender<MinecraftSkin3DControl>(
            IsSlimProperty, ShowElytraProperty, CheckerBrushAProperty, CheckerBrushBProperty);
    }

    public MinecraftSkin3DControl()
    {
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.Hand);
    }

    internal void SetCameraAngles(double yawDeg, double pitchDeg)
    {
        _yawDeg = yawDeg;
        _pitchDeg = pitchDeg;
        InvalidateVisual();
    }

    internal int[] RenderPixelsForTest(int width, int height)
    {
        EnsureFrame(width, height);
        Array.Clear(_colorBuf);
        Array.Fill(_zBuf, float.MaxValue);
        RasterizeScene(width, height);
        return (int[])_colorBuf.Clone();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SkinBytesProperty)
        {
            _skinTex = DecodeTexture(SkinBytes);
            InvalidateVisual();
        }
        else if (change.Property == CapeBytesProperty)
        {
            _capeTex = DecodeTexture(CapeBytes);
            InvalidateVisual();
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.ClickCount >= 2)
        {
            _yawDeg = 22.0;
            _pitchDeg = 8.0;
            _zoom = 1.0;
            InvalidateVisual();
            e.Handled = true;
            return;
        }
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            _dragging = true;
            _lastPointer = e.GetPosition(this);
            e.Pointer.Capture(this);
            e.Handled = true;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_dragging) return;
        var pos = e.GetPosition(this);
        var dx = pos.X - _lastPointer.X;
        var dy = pos.Y - _lastPointer.Y;
        _lastPointer = pos;
        _yawDeg += dx * 0.75;
        _pitchDeg = Math.Clamp(_pitchDeg + dy * 0.55, -60.0, 60.0);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_dragging) return;
        _dragging = false;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _dragging = false;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        _zoom = Math.Clamp(_zoom + e.Delta.Y * 0.08, 0.65, 1.85);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _frame?.Dispose();
        _frame = null;
    }

    public override void Render(DrawingContext context)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w < 4 || h < 4) return;

        // Subtle theme-aware checkerboard backdrop.
        const double cell = 14.0;
        var a = CheckerBrushA;
        var b = CheckerBrushB;
        if (a != null)
            context.FillRectangle(a, new Rect(0, 0, w, h));
        if (b != null)
        {
            for (double y = 0; y < h; y += cell)
            {
                int row = (int)(y / cell);
                for (double x = (row % 2 == 0 ? 0 : cell); x < w; x += cell * 2)
                    context.FillRectangle(b, new Rect(x, y, Math.Min(cell, w - x), Math.Min(cell, h - y)));
            }
        }

        if (_skinTex == null) return;

        int rw = Math.Clamp((int)Math.Round(w), 64, 512);
        int rh = Math.Clamp((int)Math.Round(h), 64, 512);
        EnsureFrame(rw, rh);
        Array.Clear(_colorBuf);
        Array.Fill(_zBuf, float.MaxValue);

        RasterizeScene(rw, rh);

        using (var fb = _frame!.Lock())
        {
            for (int row = 0; row < rh; row++)
                Marshal.Copy(_colorBuf, row * rw, IntPtr.Add(fb.Address, row * fb.RowBytes), rw);
        }

        context.DrawImage(_frame, new Rect(0, 0, w, h));
    }

    private void RasterizeScene(int rw, int rh)
    {
        float yaw = (float)(_yawDeg * Math.PI / 180.0);
        float pitch = (float)(_pitchDeg * Math.PI / 180.0);
        var rot = Matrix4x4.CreateRotationY(yaw) * Matrix4x4.CreateRotationX(pitch);
        float scale = (float)(Math.Min(rw, rh) * 0.0255 * _zoom);
        float cx = rw * 0.5f;
        float cy = rh * 0.52f;

        bool legacy = _skinTex!.Height < 64;
        float armW = IsSlim ? 3f : 4f;
        float armX = 4f + armW * 0.5f;

        // Inner base body
        DrawBox(_skinTex, 8, 8, 8, new(0, 10, 0), 0, 0, 0f, false, rot, scale, cx, cy, isOverlay: false);
        DrawBox(_skinTex, 8, 12, 4, new(0, 0, 0), 16, 16, 0f, false, rot, scale, cx, cy, isOverlay: false);
        DrawBox(_skinTex, armW, 12, 4, new(-armX, 0, 0), 40, 16, 0f, false, rot, scale, cx, cy, isOverlay: false);
        DrawBox(_skinTex, armW, 12, 4, new(armX, 0, 0), legacy ? 40 : 32, legacy ? 16 : 48, 0f, legacy, rot, scale, cx, cy, isOverlay: false);
        DrawBox(_skinTex, 4, 12, 4, new(-2, -12, 0), 0, 16, 0f, false, rot, scale, cx, cy, isOverlay: false);
        DrawBox(_skinTex, 4, 12, 4, new(2, -12, 0), legacy ? 0 : 16, legacy ? 16 : 48, 0f, legacy, rot, scale, cx, cy, isOverlay: false);

        // Outer wearable layers (hat + modern 64x64 jacket/sleeves/pants)
        DrawBox(_skinTex, 8, 8, 8, new(0, 10, 0), 32, 0, 0.5f, false, rot, scale, cx, cy, isOverlay: true);
        if (!legacy)
        {
            DrawBox(_skinTex, 8, 12, 4, new(0, 0, 0), 16, 32, 0.25f, false, rot, scale, cx, cy, isOverlay: true);
            DrawBox(_skinTex, armW, 12, 4, new(-armX, 0, 0), 40, 32, 0.25f, false, rot, scale, cx, cy, isOverlay: true);
            DrawBox(_skinTex, armW, 12, 4, new(armX, 0, 0), 48, 48, 0.25f, false, rot, scale, cx, cy, isOverlay: true);
            DrawBox(_skinTex, 4, 12, 4, new(-2, -12, 0), 0, 32, 0.25f, false, rot, scale, cx, cy, isOverlay: true);
            DrawBox(_skinTex, 4, 12, 4, new(2, -12, 0), 0, 48, 0.25f, false, rot, scale, cx, cy, isOverlay: true);
        }

        // Cape or Elytra on the back
        if (_capeTex != null)
        {
            if (ShowElytra)
                DrawElytra(_capeTex, rot, scale, cx, cy);
            else
                DrawCape(_capeTex, rot, scale, cx, cy);
        }
    }

    private void EnsureFrame(int w, int h)
    {
        if (_frame != null && _frameW == w && _frameH == h) return;
        _frame?.Dispose();
        _frameW = w;
        _frameH = h;
        _frame = new WriteableBitmap(new PixelSize(w, h), new Avalonia.Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Unpremul);
        _colorBuf = new int[w * h];
        _zBuf = new float[w * h];
    }

    private void DrawCape(RgbaTexture tex, Matrix4x4 viewRot, float scale, float cx, float cy)
    {
        // Cape front artwork sits at (1,1,10,16) (+Z) and inner lining at (12,1,10,16) (-Z).
        // Rotate 180 deg around Y so the artwork faces outward on the player's back (-Z), un-mirrored.
        var localOffset = new Vector3(0f, -8f, 0.5f);
        var boxMat = Matrix4x4.CreateTranslation(localOffset)
                   * Matrix4x4.CreateRotationY(MathF.PI)
                   * Matrix4x4.CreateRotationX(0.11f)
                   * Matrix4x4.CreateTranslation(0f, 6f, -2.26f)
                   * viewRot;
        DrawBoxTransformed(tex, 10, 16, 1, 0, 0, 0f, false, boxMat, scale, cx, cy, isOverlay: false);
    }

    private void DrawElytra(RgbaTexture tex, Matrix4x4 viewRot, float scale, float cx, float cy)
    {
        bool hasNativeElytra = tex.Width >= 46 && tex.Height >= 22 && RegionHasOpaquePixels(tex, 24, 2, 10, 20);
        int uBase = hasNativeElytra ? 22 : 0;
        int vBase = 0;
        float w = 10f;
        float h = hasNativeElytra ? 20f : 16f;
        float d = hasNativeElytra ? 2f : 1f;
        float halfD = d * 0.5f;

        // Match vanilla ElytraModel: 10x20x2 wings pivoted at the upper shoulders (+/-5, 6, -2.4),
        // angled outward symmetrically with a subtle +/-Y cant so left/right wings meet cleanly along
        // the center spine (x = 0) instead of one wing chopping across the other.
        var leftMat = Matrix4x4.CreateTranslation(w * 0.5f, -h * 0.5f, halfD)
                    * Matrix4x4.CreateRotationY(MathF.PI + 0.10f)
                    * Matrix4x4.CreateRotationZ(0.2617994f)
                    * Matrix4x4.CreateRotationX(0.2617994f)
                    * Matrix4x4.CreateTranslation(5f, 6f, -2.40f)
                    * viewRot;

        var rightMat = Matrix4x4.CreateTranslation(-w * 0.5f, -h * 0.5f, halfD)
                     * Matrix4x4.CreateRotationY(MathF.PI - 0.10f)
                     * Matrix4x4.CreateRotationZ(-0.2617994f)
                     * Matrix4x4.CreateRotationX(0.2617994f)
                     * Matrix4x4.CreateTranslation(-5f, 6f, -2.40f)
                     * viewRot;

        DrawBoxTransformed(tex, w, h, d, uBase, vBase, 0f, false, leftMat, scale, cx, cy, isOverlay: false);
        DrawBoxTransformed(tex, w, h, d, uBase, vBase, 0f, true, rightMat, scale, cx, cy, isOverlay: false);
    }

    private void DrawBox(RgbaTexture tex, float w, float h, float d, Vector3 center,
        int u, int v, float inflate, bool mirrorX, Matrix4x4 viewRot, float scale, float cx, float cy, bool isOverlay)
    {
        var mat = Matrix4x4.CreateTranslation(center) * viewRot;
        DrawBoxTransformed(tex, w, h, d, u, v, inflate, mirrorX, mat, scale, cx, cy, isOverlay);
    }

    private void DrawBoxTransformed(RgbaTexture tex, float w, float h, float d,
        int u, int v, float inflate, bool mirrorX, Matrix4x4 mat, float scale, float cx, float cy, bool isOverlay)
    {
        float hx = w * 0.5f + inflate;
        float hy = h * 0.5f + inflate;
        float hz = d * 0.5f + inflate;
        int iw = (int)w, ih = (int)h, id = (int)d;

        // Corner definitions (+Z = player front facing viewer at yaw=0)
        Vector3 p000 = new(-hx, -hy, -hz), p100 = new(hx, -hy, -hz);
        Vector3 p010 = new(-hx, hy, -hz),  p110 = new(hx, hy, -hz);
        Vector3 p001 = new(-hx, -hy, hz),  p101 = new(hx, -hy, hz);
        Vector3 p011 = new(-hx, hy, hz),   p111 = new(hx, hy, hz);

        // Front (+Z)
        DrawQuad(tex, p011, p111, p101, p001, u + id, v + id, iw, ih, mirrorX, mat, scale, cx, cy, isOverlay);
        // Back (-Z)
        DrawQuad(tex, p110, p010, p000, p100, u + id + iw + id, v + id, iw, ih, mirrorX, mat, scale, cx, cy, isOverlay);
        // Right (-X)
        DrawQuad(tex, p010, p011, p001, p000, mirrorX ? u + id + iw : u, v + id, id, ih, mirrorX, mat, scale, cx, cy, isOverlay);
        // Left (+X)
        DrawQuad(tex, p111, p110, p100, p101, mirrorX ? u : u + id + iw, v + id, id, ih, mirrorX, mat, scale, cx, cy, isOverlay);
        // Top (+Y)
        DrawQuad(tex, p010, p110, p111, p011, u + id, v, iw, id, mirrorX, mat, scale, cx, cy, isOverlay);
        // Bottom (-Y)
        DrawQuad(tex, p001, p101, p100, p000, u + id + iw, v, iw, id, mirrorX, mat, scale, cx, cy, isOverlay);
    }

    private void DrawQuad(RgbaTexture tex, Vector3 a, Vector3 b, Vector3 c, Vector3 d,
        int u0, int v0, int uw, int vh, bool mirrorU, Matrix4x4 mat, float scale, float cx, float cy, bool isOverlay)
    {
        var ta = Vector3.Transform(a, mat);
        var tb = Vector3.Transform(b, mat);
        var tc = Vector3.Transform(c, mat);
        var td = Vector3.Transform(d, mat);

        var n = Vector3.Cross(tb - ta, tc - ta);
        if (!isOverlay && n.Z >= 0) return;

        float nLen = n.Length();
        float shade = 1.0f;
        if (nLen > 1e-5f)
        {
            var nn = n / nLen;
            if (isOverlay && nn.Z > 0) nn = -nn;
            var light = Vector3.Normalize(new(-0.32f, 0.55f, -0.77f));
            shade = Math.Clamp(0.76f + 0.24f * Math.Max(0f, Vector3.Dot(nn, light)), 0.72f, 1.0f);
        }

        float ua = mirrorU ? u0 + uw : u0;
        float ub = mirrorU ? u0 : u0 + uw;
        float va = v0;
        float vb = v0 + vh;

        RasterizeTri(tex, ta, tb, tc, ua, va, ub, va, ub, vb, scale, cx, cy, shade);
        RasterizeTri(tex, ta, tc, td, ua, va, ub, vb, ua, vb, scale, cx, cy, shade);
    }

    private void RasterizeTri(RgbaTexture tex, Vector3 a, Vector3 b, Vector3 c,
        float u0, float v0, float u1, float v1, float u2, float v2,
        float scale, float cx, float cy, float shade)
    {
        const float camDist = 62f;
        float za = camDist - a.Z, zb = camDist - b.Z, zc = camDist - c.Z;
        if (za <= 4f || zb <= 4f || zc <= 4f) return;

        float pa = camDist / za, pb = camDist / zb, pc = camDist / zc;
        float sx0 = cx + a.X * scale * pa, sy0 = cy - a.Y * scale * pa;
        float sx1 = cx + b.X * scale * pb, sy1 = cy - b.Y * scale * pb;
        float sx2 = cx + c.X * scale * pc, sy2 = cy - c.Y * scale * pc;

        float area = (sx1 - sx0) * (sy2 - sy0) - (sx2 - sx0) * (sy1 - sy0);
        if (MathF.Abs(area) < 0.05f) return;
        float invArea = 1f / area;

        int minX = Math.Max(0, (int)MathF.Floor(MathF.Min(sx0, MathF.Min(sx1, sx2))));
        int maxX = Math.Min(_frameW - 1, (int)MathF.Ceiling(MathF.Max(sx0, MathF.Max(sx1, sx2))));
        int minY = Math.Max(0, (int)MathF.Floor(MathF.Min(sy0, MathF.Min(sy1, sy2))));
        int maxY = Math.Min(_frameH - 1, (int)MathF.Ceiling(MathF.Max(sy0, MathF.Max(sy1, sy2))));

        float invZa = 1f / za, invZb = 1f / zb, invZc = 1f / zc;
        float uz0 = u0 * invZa, vz0 = v0 * invZa;
        float uz1 = u1 * invZb, vz1 = v1 * invZb;
        float uz2 = u2 * invZc, vz2 = v2 * invZc;

        for (int y = minY; y <= maxY; y++)
        {
            float py = y + 0.5f;
            int rowOff = y * _frameW;
            for (int x = minX; x <= maxX; x++)
            {
                float px = x + 0.5f;
                float w0 = ((sx1 - px) * (sy2 - py) - (sx2 - px) * (sy1 - py)) * invArea;
                float w1 = ((sx2 - px) * (sy0 - py) - (sx0 - px) * (sy2 - py)) * invArea;
                float w2 = 1f - w0 - w1;
                if (w0 < -0.001f || w1 < -0.001f || w2 < -0.001f) continue;

                float invZ = w0 * invZa + w1 * invZb + w2 * invZc;
                float z = 1f / invZ;
                int idx = rowOff + x;
                if (z >= _zBuf[idx]) continue;

                int tu = Math.Clamp((int)MathF.Floor((w0 * uz0 + w1 * uz1 + w2 * uz2) * z), 0, tex.Width - 1);
                int tv = Math.Clamp((int)MathF.Floor((w0 * vz0 + w1 * vz1 + w2 * vz2) * z), 0, tex.Height - 1);
                uint pxCol = tex.PixelsBgra[tv * tex.Width + tu];
                uint alpha = pxCol >> 24;
                if (alpha < 128) continue;

                _zBuf[idx] = z;
                uint r = (uint)Math.Clamp((int)(((pxCol >> 16) & 0xFF) * shade), 0, 255);
                uint g = (uint)Math.Clamp((int)(((pxCol >> 8) & 0xFF) * shade), 0, 255);
                uint bl = (uint)Math.Clamp((int)((pxCol & 0xFF) * shade), 0, 255);
                _colorBuf[idx] = unchecked((int)((0xFFu << 24) | (r << 16) | (g << 8) | bl));
            }
        }
    }

    private static bool RegionHasOpaquePixels(RgbaTexture tex, int x0, int y0, int w, int h)
    {
        for (int y = y0; y < Math.Min(y0 + h, tex.Height); y++)
        {
            for (int x = x0; x < Math.Min(x0 + w, tex.Width); x++)
            {
                if ((tex.PixelsBgra[y * tex.Width + x] >> 24) > 16)
                    return true;
            }
        }
        return false;
    }

    private static RgbaTexture? DecodeTexture(byte[]? pngBytes)
    {
        if (pngBytes is not { Length: > 0 }) return null;
        try
        {
            using var ms = new MemoryStream(pngBytes);
            using var bmp = new Bitmap(ms);
            int w = bmp.PixelSize.Width;
            int h = bmp.PixelSize.Height;
            if (w <= 0 || h <= 0 || w > 1024 || h > 1024) return null;

            var buf = new uint[w * h];
            var handle = GCHandle.Alloc(buf, GCHandleType.Pinned);
            try
            {
                bmp.CopyPixels(new PixelRect(0, 0, w, h), handle.AddrOfPinnedObject(), buf.Length * 4, w * 4);
            }
            finally
            {
                handle.Free();
            }
            return new RgbaTexture(w, h, buf);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Renders a crisp front+back thumbnail of a skin texture for the saved skins grid.</summary>
    public static Bitmap? RenderSkinThumbnail(byte[]? skinBytes, bool isSlim)
    {
        var tex = DecodeTexture(skinBytes);
        if (tex == null) return null;
        bool legacy = tex.Height < 64;
        int armW = isSlim ? 3 : 4;
        const int cw = 36, ch = 32;
        var outPx = new uint[cw * ch];

        void Blit(int sx, int sy, int sw, int sh, int dx, int dy, bool flipX = false, bool overlay = false)
        {
            for (int y = 0; y < sh; y++)
            {
                int ty = sy + y;
                if (ty < 0 || ty >= tex.Height || dy + y < 0 || dy + y >= ch) continue;
                for (int x = 0; x < sw; x++)
                {
                    int tx = sx + (flipX ? sw - 1 - x : x);
                    if (tx < 0 || tx >= tex.Width || dx + x < 0 || dx + x >= cw) continue;
                    uint c = tex.PixelsBgra[ty * tex.Width + tx];
                    if (overlay && (c >> 24) < 128) continue;
                    if ((c >> 24) < 16) continue;
                    outPx[(dy + y) * cw + (dx + x)] = c;
                }
            }
        }

        // Front (x=0..16)
        Blit(8, 8, 8, 8, 4, 0);
        Blit(40, 8, 8, 8, 4, 0, overlay: true);
        Blit(20, 20, 8, 12, 4, 8);
        Blit(44, 20, armW, 12, 4 - armW, 8);
        Blit(legacy ? 44 : 36, legacy ? 20 : 52, armW, 12, 12, 8, flipX: legacy);
        Blit(4, 20, 4, 12, 4, 20);
        Blit(legacy ? 4 : 20, legacy ? 20 : 52, 4, 12, 8, 20, flipX: legacy);
        if (!legacy)
        {
            Blit(20, 36, 8, 12, 4, 8, overlay: true);
            Blit(44, 36, armW, 12, 4 - armW, 8, overlay: true);
            Blit(52, 52, armW, 12, 12, 8, overlay: true);
            Blit(4, 36, 4, 12, 4, 20, overlay: true);
            Blit(4, 52, 4, 12, 8, 20, overlay: true);
        }

        // Back (x=20..36)
        int ox = 20;
        Blit(24, 8, 8, 8, ox + 4, 0);
        Blit(56, 8, 8, 8, ox + 4, 0, overlay: true);
        Blit(32, 20, 8, 12, ox + 4, 8);
        Blit(legacy ? 52 : 44, legacy ? 20 : 52, armW, 12, ox + 4 - armW, 8, flipX: legacy);
        Blit(52, 20, armW, 12, ox + 12, 8);
        Blit(legacy ? 12 : 28, legacy ? 20 : 52, 4, 12, ox + 4, 20, flipX: legacy);
        Blit(12, 20, 4, 12, ox + 8, 20);

        return CreateScaledBitmap(outPx, cw, ch, 2);
    }

    /// <summary>Renders a crisp 32x32 front head avatar (face + hat layer) PNG from skin bytes.</summary>
    public static byte[]? RenderHeadAvatarPng(byte[]? skinBytes)
    {
        var tex = DecodeTexture(skinBytes);
        if (tex == null || tex.Width < 16 || tex.Height < 16) return null;
        const int cw = 8, ch = 8;
        var outPx = new uint[cw * ch];
        for (int y = 0; y < ch; y++)
        {
            for (int x = 0; x < cw; x++)
            {
                uint basePx = tex.PixelsBgra[(8 + y) * tex.Width + (8 + x)];
                uint c = basePx;
                if (tex.Width >= 48)
                {
                    uint hatPx = tex.PixelsBgra[(8 + y) * tex.Width + (40 + x)];
                    uint hatA = hatPx >> 24;
                    if (hatA >= 128)
                    {
                        c = hatPx;
                    }
                    else if (hatA > 0)
                    {
                        float a = hatA / 255f;
                        float ia = 1f - a;
                        uint r = (uint)Math.Clamp((int)(((hatPx >> 16) & 0xFF) * a + ((basePx >> 16) & 0xFF) * ia), 0, 255);
                        uint g = (uint)Math.Clamp((int)(((hatPx >> 8) & 0xFF) * a + ((basePx >> 8) & 0xFF) * ia), 0, 255);
                        uint b = (uint)Math.Clamp((int)((hatPx & 0xFF) * a + (basePx & 0xFF) * ia), 0, 255);
                        c = (0xFFu << 24) | (r << 16) | (g << 8) | b;
                    }
                }
                outPx[y * cw + x] = c;
            }
        }
        using var bmp = CreateScaledBitmap(outPx, cw, ch, 4);
        using var ms = new MemoryStream();
        bmp.Save(ms, PngBitmapEncoderOptions.Default);
        return ms.ToArray();
    }

    /// <summary>Extracts a crisp front preview image (10x16 scaled nearest-neighbor) from a cape PNG.</summary>
    public static Bitmap? RenderCapePreview(byte[]? capeBytes, int scaleFactor = 8)
    {
        var tex = DecodeTexture(capeBytes);
        if (tex == null || tex.Width < 12 || tex.Height < 17) return null;
        const int cw = 10, ch = 16;
        var outPx = new uint[cw * ch];
        for (int y = 0; y < ch; y++)
            for (int x = 0; x < cw; x++)
                outPx[y * cw + x] = tex.PixelsBgra[(y + 1) * tex.Width + (x + 1)];
        return CreateScaledBitmap(outPx, cw, ch, Math.Clamp(scaleFactor, 1, 16));
    }

    private static Bitmap CreateScaledBitmap(uint[] src, int sw, int sh, int scale)
    {
        int dw = sw * scale, dh = sh * scale;
        var scaled = new int[dw * dh];
        for (int y = 0; y < dh; y++)
        {
            int sy = y / scale;
            int dstRow = y * dw;
            int srcRow = sy * sw;
            for (int x = 0; x < dw; x++)
                scaled[dstRow + x] = unchecked((int)src[srcRow + x / scale]);
        }

        var wb = new WriteableBitmap(new PixelSize(dw, dh), new Avalonia.Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Unpremul);
        using (var fb = wb.Lock())
        {
            for (int y = 0; y < dh; y++)
                Marshal.Copy(scaled, y * dw, IntPtr.Add(fb.Address, y * fb.RowBytes), dw);
        }
        return wb;
    }
}
