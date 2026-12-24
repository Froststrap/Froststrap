// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace Froststrap.UI.Elements.Controls;

internal sealed class Avatar3DView : Control
{
    private const int RenderWidth = 1024;
    private const int RenderHeight = 320;
    private const float DragSensitivity = 0.7f;
    private const float MinPitchDegrees = -85f;
    private const float MaxPitchDegrees = 85f;

    public static readonly StyledProperty<Avatar3DModel?> ModelProperty =
        AvaloniaProperty.Register<Avatar3DView, Avatar3DModel?>(nameof(Model));

    private WriteableBitmap? _bitmap;
    private float _yawDegrees;
    private float _pitchDegrees;
    private bool _dragging;
    private double _dragStartX;
    private double _dragStartY;
    private float _dragStartYaw;
    private float _dragStartPitch;

    public Avatar3DView()
    {
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.SizeAll);
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.HighQuality);
    }

    static Avatar3DView()
    {
        ModelProperty.Changed.AddClassHandler<Avatar3DView>((view, _) => view.OnModelChanged());
    }

    public Avatar3DModel? Model
    {
        get => GetValue(ModelProperty);
        set => SetValue(ModelProperty, value);
    }

    private void OnModelChanged()
    {
        _yawDegrees = 0f;
        _pitchDegrees = 0f;
        _dragging = false;
        RenderModel();
    }

    private void RenderModel()
    {
        if (Model is not { } model)
        {
            _bitmap?.Dispose();
            _bitmap = null;
            InvalidateVisual();
            return;
        }

        _bitmap ??= new WriteableBitmap(
            new PixelSize(RenderWidth, RenderHeight),
            new Avalonia.Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Premul);

        int[] pixels = Avatar3DRenderer.Render(
            model,
            _yawDegrees,
            _pitchDegrees,
            RenderWidth,
            RenderHeight,
            GetOutlineColor());

        using (ILockedFramebuffer framebuffer = _bitmap.Lock())
        {
            int rowBytes = RenderWidth * sizeof(int);

            if (framebuffer.RowBytes == rowBytes)
            {
                Marshal.Copy(pixels, 0, framebuffer.Address, pixels.Length);
            }
            else
            {
                for (int y = 0; y < RenderHeight; y++)
                    Marshal.Copy(pixels, y * RenderWidth, IntPtr.Add(framebuffer.Address, y * framebuffer.RowBytes), RenderWidth);
            }
        }

        InvalidateVisual();
    }

    private static int GetOutlineColor()
    {
        uint r = 255, g = 255, b = 255;

        if (Application.Current?.FindResource("TextFillColorPrimaryBrush") is ISolidColorBrush brush)
        {
            Color color = brush.Color;
            r = color.R;
            g = color.G;
            b = color.B;
        }

        return unchecked((int)(0xFF000000u | (r << 16) | (g << 8) | b));
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        if (_bitmap is null)
            return;

        double boundsWidth = Bounds.Width;
        double boundsHeight = Bounds.Height;
        if (boundsWidth <= 0 || boundsHeight <= 0)
            return;

        double sourceWidth = _bitmap.PixelSize.Width;
        double sourceHeight = _bitmap.PixelSize.Height;
        double scale = Math.Min(boundsWidth / sourceWidth, boundsHeight / sourceHeight);
        double width = sourceWidth * scale;
        double height = sourceHeight * scale;
        var destination = new Rect((boundsWidth - width) / 2, (boundsHeight - height) / 2, width, height);

        using (context.PushRenderOptions(new RenderOptions
        {
            BitmapInterpolationMode = BitmapInterpolationMode.HighQuality
        }))
        {
            context.DrawImage(_bitmap, new Rect(0, 0, sourceWidth, sourceHeight), destination);
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);

        if (Model is null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        _dragging = true;
        Point position = e.GetPosition(this);
        _dragStartX = position.X;
        _dragStartY = position.Y;
        _dragStartYaw = _yawDegrees;
        _dragStartPitch = _pitchDegrees;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);

        if (!_dragging)
            return;

        Point position = e.GetPosition(this);
        _yawDegrees = _dragStartYaw + (float)(position.X - _dragStartX) * DragSensitivity;
        _pitchDegrees = Math.Clamp(
            _dragStartPitch + (float)(position.Y - _dragStartY) * DragSensitivity,
            MinPitchDegrees,
            MaxPitchDegrees);
        RenderModel();
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);

        if (!_dragging)
            return;

        _dragging = false;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _dragging = false;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        if (Model is not null && _bitmap is null)
            RenderModel();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _dragging = false;
        _bitmap?.Dispose();
        _bitmap = null;
    }
}

internal static class Avatar3DRenderer
{
    private const int OutlineRadius = 2;

    public static int[] Render(Avatar3DModel model, float yawDegrees, float pitchDegrees, int width, int height, int outlineColor)
    {
        var pixels = new int[width * height];
        var invZBuffer = new float[width * height];
        var opaque = new bool[width * height];

        float yaw = yawDegrees * (MathF.PI / 180f);
        float cos = MathF.Cos(yaw);
        float sin = MathF.Sin(yaw);
        float pitch = pitchDegrees * (MathF.PI / 180f);
        float cosPitch = MathF.Cos(pitch);
        float sinPitch = MathF.Sin(pitch);

        Vector3 forward = Vector3.Normalize(-model.CameraDirection);
        Vector3 right = Vector3.Cross(Vector3.UnitY, forward);
        if (right.LengthSquared() < 0.0001f)
            right = Vector3.UnitX;
        else
            right = Vector3.Normalize(right);

        Vector3 up = Vector3.Normalize(Vector3.Cross(forward, right));
        float fovRadians = model.FovDegrees * (MathF.PI / 180f);
        float distance = model.Radius / MathF.Sin(fovRadians * 0.5f) * 0.9f;
        Vector3 cameraPosition = model.CameraDirection * distance;
        float focal = height * 0.5f / MathF.Tan(fovRadians * 0.5f);

        Vector3 lightDirection = Vector3.Normalize(right * 0.35f + up * 0.65f - forward * 0.6f);

        int vertexCount = model.Vertices.Length;
        var rotatedVertices = new Vector3[vertexCount];
        var screenX = new float[vertexCount];
        var screenY = new float[vertexCount];
        var invZ = new float[vertexCount];
        var visible = new bool[vertexCount];

        for (int i = 0; i < vertexCount; i++)
        {
            Vector3 relative = model.Vertices[i] - model.Center;
            Vector3 yawed = new(
                relative.X * cos + relative.Z * sin,
                relative.Y,
                -relative.X * sin + relative.Z * cos);
            Vector3 rotated = new(
                yawed.X,
                yawed.Y * cosPitch - yawed.Z * sinPitch,
                yawed.Y * sinPitch + yawed.Z * cosPitch);

            rotatedVertices[i] = rotated;

            Vector3 view = rotated - cameraPosition;
            float depth = Vector3.Dot(view, forward);
            if (depth <= 0.01f)
                continue;

            float x = Vector3.Dot(view, right);
            float y = Vector3.Dot(view, up);

            screenX[i] = width * 0.5f + x * focal / depth;
            screenY[i] = height * 0.5f - y * focal / depth;
            invZ[i] = 1f / depth;
            visible[i] = true;
        }

        foreach (Avatar3DTriangle triangle in model.Triangles)
        {
            if (!visible[triangle.I0] || !visible[triangle.I1] || !visible[triangle.I2])
                continue;

            float x0 = screenX[triangle.I0];
            float y0 = screenY[triangle.I0];
            float x1 = screenX[triangle.I1];
            float y1 = screenY[triangle.I1];
            float x2 = screenX[triangle.I2];
            float y2 = screenY[triangle.I2];

            float area = Cross2D(x0, y0, x1, y1, x2, y2);
            if (MathF.Abs(area) < 0.001f)
                continue;

            float invArea = 1f / area;

            int minX = Math.Max(0, (int)MathF.Floor(MathF.Min(x0, MathF.Min(x1, x2))));
            int maxX = Math.Min(width - 1, (int)MathF.Ceiling(MathF.Max(x0, MathF.Max(x1, x2))));
            int minY = Math.Max(0, (int)MathF.Floor(MathF.Min(y0, MathF.Min(y1, y2))));
            int maxY = Math.Min(height - 1, (int)MathF.Ceiling(MathF.Max(y0, MathF.Max(y1, y2))));

            if (minX > maxX || minY > maxY)
                continue;

            Avatar3DMaterial material = model.Materials[Math.Clamp(triangle.Material, 0, model.Materials.Length - 1)];
            Avatar3DTexture? texture = material.Texture;

            Vector2 uv0 = triangle.T0 >= 0 ? model.TexCoords[triangle.T0] : Vector2.Zero;
            Vector2 uv1 = triangle.T1 >= 0 ? model.TexCoords[triangle.T1] : Vector2.Zero;
            Vector2 uv2 = triangle.T2 >= 0 ? model.TexCoords[triangle.T2] : Vector2.Zero;

            Vector3 edge1 = rotatedVertices[triangle.I1] - rotatedVertices[triangle.I0];
            Vector3 edge2 = rotatedVertices[triangle.I2] - rotatedVertices[triangle.I0];
            Vector3 normal = Vector3.Cross(edge1, edge2);
            float normalLength = normal.Length();
            float brightness = 0.64f;
            if (normalLength > 0.0001f)
            {
                normal /= normalLength;
                brightness += 0.36f * MathF.Abs(Vector3.Dot(normal, lightDirection));
            }

            brightness = Math.Clamp(brightness, 0f, 1f);

            int mipLevel = 0;
            if (texture is not null && texture.Width > 0 && texture.Height > 0)
            {
                float pixelArea = MathF.Abs(area) * 0.5f;
                float uvArea = MathF.Abs((uv1.X - uv0.X) * (uv2.Y - uv0.Y) - (uv1.Y - uv0.Y) * (uv2.X - uv0.X));
                if (pixelArea > 0.0001f && uvArea > 0.0000001f)
                {
                    float texelsPerPixel = MathF.Sqrt(uvArea * texture.Width * texture.Height / pixelArea);
                    mipLevel = (int)MathF.Floor(MathF.Log2(MathF.Max(1f, texelsPerPixel)));
                }
            }

            float z0 = invZ[triangle.I0];
            float z1 = invZ[triangle.I1];
            float z2 = invZ[triangle.I2];

            float u0z = uv0.X * z0, v0z = uv0.Y * z0;
            float u1z = uv1.X * z1, v1z = uv1.Y * z1;
            float u2z = uv2.X * z2, v2z = uv2.Y * z2;

            for (int py = minY; py <= maxY; py++)
            {
                float y = py + 0.5f;
                int row = py * width;

                for (int px = minX; px <= maxX; px++)
                {
                    float x = px + 0.5f;

                    float b0 = Cross2D(x1, y1, x2, y2, x, y) * invArea;
                    float b1 = Cross2D(x2, y2, x0, y0, x, y) * invArea;
                    float b2 = 1f - b0 - b1;

                    if (b0 < -0.0001f || b1 < -0.0001f || b2 < -0.0001f)
                        continue;

                    float interpolatedInvZ = b0 * z0 + b1 * z1 + b2 * z2;
                    int index = row + px;

                    if (interpolatedInvZ <= invZBuffer[index])
                        continue;

                    invZBuffer[index] = interpolatedInvZ;
                    float depth = 1f / interpolatedInvZ;
                    float u = (b0 * u0z + b1 * u1z + b2 * u2z) * depth;
                    float v = (b0 * v0z + b1 * v1z + b2 * v2z) * depth;

                    SKColor color = texture?.Sample(u, v, mipLevel) ?? material.Color;
                    byte r = (byte)Math.Clamp((int)(color.Red * brightness), 0, 255);
                    byte g = (byte)Math.Clamp((int)(color.Green * brightness), 0, 255);
                    byte b = (byte)Math.Clamp((int)(color.Blue * brightness), 0, 255);

                    pixels[index] = unchecked((int)(0xFF000000u | ((uint)r << 16) | ((uint)g << 8) | b));
                    opaque[index] = true;
                }
            }
        }

        int radiusSquared = OutlineRadius * OutlineRadius;

        for (int y = 0; y < height; y++)
        {
            int row = y * width;

            for (int x = 0; x < width; x++)
            {
                if (!opaque[row + x])
                    continue;

                int minY = Math.Max(0, y - OutlineRadius);
                int maxY = Math.Min(height - 1, y + OutlineRadius);
                int minX = Math.Max(0, x - OutlineRadius);
                int maxX = Math.Min(width - 1, x + OutlineRadius);

                for (int oy = minY; oy <= maxY; oy++)
                {
                    int dy = oy - y;
                    int outlineRow = oy * width;

                    for (int ox = minX; ox <= maxX; ox++)
                    {
                        int dx = ox - x;
                        if (dx * dx + dy * dy > radiusSquared)
                            continue;

                        int outlineIndex = outlineRow + ox;
                        if (!opaque[outlineIndex])
                            pixels[outlineIndex] = outlineColor;
                    }
                }
            }
        }

        return pixels;
    }

    private static float Cross2D(float ax, float ay, float bx, float by, float cx, float cy) =>
        (bx - ax) * (cy - ay) - (by - ay) * (cx - ax);
}
