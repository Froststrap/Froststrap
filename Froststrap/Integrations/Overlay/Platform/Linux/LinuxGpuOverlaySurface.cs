// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Embedding;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.OpenGL.Egl;
using Avalonia.Platform;
using Avalonia.Platform.Surfaces;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using Avalonia.VisualTree;

using Froststrap.Backend;

using System.Runtime.InteropServices;

namespace Froststrap.Integrations.Overlay.Platform.Linux
{
    internal interface ILinuxOverlaySurface : IDisposable
    {
        int Id { get; }

        Window Window { get; }

        Control Content { get; }

        bool Tracked { get; }

        bool Showing { get; set; }

        void FadeShowing(bool showing) => Showing = showing;

        void Render(int width, int height);

        void Handle(LinuxOverlay.InputEvent e);
    }

    internal static partial class WaylandEgl
    {
        private const string Library = "libwayland-egl.so.1";

        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        [LibraryImport(Library, EntryPoint = "wl_egl_window_create")]
        public static partial IntPtr Create(IntPtr surface, int width, int height);

        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        [LibraryImport(Library, EntryPoint = "wl_egl_window_resize")]
        public static partial void Resize(IntPtr window, int width, int height, int dx, int dy);

        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        [LibraryImport(Library, EntryPoint = "wl_egl_window_destroy")]
        public static partial void Destroy(IntPtr window);
    }

    internal sealed class LinuxGpu : IDisposable
    {
        private const int EglPlatformWaylandKhr = 0x31D8;

        private static LinuxGpu? _instance;
        private static bool _failed;

        private readonly EglDisplay _display;

        private LinuxGpu(EglDisplay display, Compositor compositor)
        {
            _display = display;
            Compositor = compositor;
        }

        public void Dispose() => _display.Dispose();

        public Compositor Compositor { get; }

        public static LinuxGpu? Instance
        {
            get
            {
                if (_instance is not null || _failed)
                    return _instance;

                if (Environment.GetEnvironmentVariable("FROSTSTRAP_OVERLAY_CPU") == "1")
                {
                    _failed = true;
                    App.Logger.Info("LinuxGpu: GPU rendering disabled by FROSTSTRAP_OVERLAY_CPU");
                    return null;
                }

                try
                {
                    IntPtr display = LinuxOverlay.WlDisplay();

                    if (display == IntPtr.Zero)
                        throw new InvalidOperationException("the overlay has no Wayland connection");

                    EglDisplay egl = new(new EglDisplayCreationOptions
                    {
                        Egl = new EglInterface(),
                        PlatformType = EglPlatformWaylandKhr,
                        PlatformDisplay = display,
                        SupportsMultipleContexts = true,
                        SupportsContextSharing = true
                    });

                    try
                    {
                        _instance = new LinuxGpu(egl, new Compositor(new EglPlatformGraphics(egl), false));
                    }
                    catch
                    {
                        egl.Dispose();
                        throw;
                    }
                    App.Logger.Info("LinuxGpu: overlay renders with EGL on the Wayland connection");
                }
                catch (Exception ex)
                {
                    _failed = true;
                    App.Logger.Warn($"LinuxGpu: GPU rendering unavailable, using the CPU renderer: {ex.Message}");
                }

                return _instance;
            }
        }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2216", Justification = "The EGL window must be destroyed on the UI thread after the renderer releases it, which a finalizer cannot do.")]
    internal sealed class LinuxGpuOverlaySurface : ILinuxOverlaySurface
    {
        private static IKeyboardDevice Keyboard => _keyboard ??= AvaloniaLocator.Current.GetService<IKeyboardDevice>() ?? new KeyboardDevice();

        private static IKeyboardDevice? _keyboard;

        private readonly LinuxGpu _gpu;
        private readonly Window _window;
        private readonly Control _content;
        private readonly Pointer _pointer = new(Pointer.GetNextFreeId(), PointerType.Mouse, true);
        private readonly MouseDevice _mouse;
        private Point _lastPoint;

        private OverlayTopLevelImpl? _impl;
        private EmbeddableControlRoot? _root;
        private IntPtr _eglWindow;
        private uint _generation;
        private PixelSize _size;
        private bool _rendering;
        private RawInputModifiers _buttons;
        private List<Avalonia.Styling.IStyle>? _styles;

        public LinuxGpuOverlaySurface(int id, Window window, Control content, LinuxGpu gpu)
        {
            Id = id;
            _window = window;
            _content = content;
            _gpu = gpu;
            _mouse = new MouseDevice(_pointer);

            window.Content = null;
            LinuxOverlay.SetExternal(id, true);
        }

        public int Id { get; }

        public Window Window => _window;

        public Control Content => _content;

        public bool Tracked { get; init; }

        public bool PreferTextInput { get; init; }

        public Action<ILinuxOverlaySurface>? FocusRequested { get; set; }

        private static readonly TimeSpan FadeDuration = TimeSpan.FromMilliseconds(200);

        private bool _fading;

        public void FadeShowing(bool showing)
        {
            _fading = true;
            Showing = showing;
            _fading = false;
        }

        public bool Showing
        {
            get;
            set
            {
                field = value;

                if (_root is not null)
                {
                    _root.Transitions = _fading
                        ? [new DoubleTransition { Property = Visual.OpacityProperty, Duration = FadeDuration, Easing = new CubicEaseOut() }]
                        : null;
                    _root.Opacity = value ? 1 : 0;
                }

                if (!value && InputRoot is not null)
                {
                    _buttons = RawInputModifiers.None;
                    Send(new RawPointerEventArgs(_mouse, Timestamp, InputRoot!, RawPointerEventType.LeaveWindow, _lastPoint, RawInputModifiers.None));
                    LinuxOverlaySurface.ResetCursor();
                }
            }
        }

        public void Render(int width, int height)
        {
            if (!LinuxOverlay.TryGetSurfaceInfo(Id, out LinuxOverlay.SurfaceInfo info) || info.Configured == 0 || info.Surface == 0)
            {
                if (Showing)
                    LinuxOverlay.Poke(Id);

                return;
            }

            if (_root is null || info.Generation != _generation)
                Build(info);

            var size = new PixelSize(Math.Max(info.Width, 1), Math.Max(info.Height, 1));

            if (size != _size && _impl is not null)
            {
                _size = size;
                WaylandEgl.Resize(_eglWindow, size.Width, size.Height, 0, 0);
                _impl.Resize(size);
            }

            if (!_rendering && _root is not null)
            {
                _root.StartRendering();
                _rendering = true;
            }
        }

        private void Build(LinuxOverlay.SurfaceInfo info)
        {
            TearDown();

            _generation = info.Generation;
            _size = new PixelSize(Math.Max(info.Width, 1), Math.Max(info.Height, 1));
            _eglWindow = WaylandEgl.Create((IntPtr)info.Surface, _size.Width, _size.Height);

            _impl = new OverlayTopLevelImpl(_gpu.Compositor, _eglWindow, _size, this);

            var root = new EmbeddableControlRoot(_impl)
            {
                Template = RootTemplate,
                Background = Brushes.Transparent,
                TransparencyLevelHint = [WindowTransparencyLevel.Transparent],
                Opacity = Showing ? 1 : 0
            };

            root.Bind(StyledElement.DataContextProperty, _window.GetObservable(StyledElement.DataContextProperty));

            if (_styles is null)
            {
                _styles = [.. _window.Styles];
                _window.Styles.Clear();
            }

            root.Styles.AddRange(_styles);

            foreach (KeyValuePair<object, object?> resource in _window.Resources)
                root.Resources[resource.Key] = resource.Value;

            root.AddHandler(InputElement.KeyDownEvent, ForwardKey, RoutingStrategies.Bubble);
            root.AddHandler(InputElement.KeyUpEvent, ForwardKey, RoutingStrategies.Bubble);

            root.Content = _content;
            root.Prepare();

            _root = root;
            App.Logger.Info($"LinuxGpuOverlaySurface: surface {Id} attached to EGL ({_size.Width}x{_size.Height}, generation {_generation})");
        }

        private void ForwardKey(object? sender, KeyEventArgs e)
        {
            if (!e.Handled)
                _window.RaiseEvent(e);
        }

        private void TearDown()
        {
            if (_root is not null)
            {
                _root.StopRendering();
                _root.Content = null;
                _root.Styles.Clear();
                _root.Dispose();
                _root = null;
            }

            _impl?.Dispose();
            _impl = null;
            _rendering = false;

            if (_eglWindow != IntPtr.Zero)
            {
                IntPtr stale = _eglWindow;
                _eglWindow = IntPtr.Zero;
                DispatcherTimer.RunOnce(() => WaylandEgl.Destroy(stale), TimeSpan.FromSeconds(1));
            }
        }

        private static readonly FuncControlTemplate<EmbeddableControlRoot> RootTemplate = new((root, scope) =>
            new Border
            {
                [!Border.BackgroundProperty] = root[!TemplatedControl.BackgroundProperty],
                Child = new VisualLayerManager
                {
                    Name = "PART_VisualLayerManager",
                    Child = new ContentPresenter
                    {
                        Name = "PART_ContentPresenter",
                        [!ContentPresenter.ContentProperty] = root[!ContentControl.ContentProperty],
                        [!ContentPresenter.ContentTemplateProperty] = root[!ContentControl.ContentTemplateProperty]
                    }.RegisterInNameScope(scope)
                }.RegisterInNameScope(scope)
            });

        private static ulong Timestamp => (ulong)Environment.TickCount64;

        private IInputRoot? InputRoot => _impl?.InputRoot;

        private void Send(RawInputEventArgs args)
        {
            if (_impl?.Input is { } input)
                input(args);
        }

        public void Handle(LinuxOverlay.InputEvent e)
        {
            if (_root is null || InputRoot is null)
                return;

            var point = new Point(e.X, e.Y);
            _lastPoint = point;
            var modifiers = (RawInputModifiers)(e.Modifiers & 0xF);

            switch (e.Kind)
            {
                case 0:
                case 2:
                    Send(new RawPointerEventArgs(_mouse, Timestamp, InputRoot!, RawPointerEventType.Move, point, modifiers | _buttons));
                    UpdateCursor();
                    break;

                case 1:
                    Send(new RawPointerEventArgs(_mouse, Timestamp, InputRoot!, RawPointerEventType.LeaveWindow, point, modifiers | _buttons));
                    LinuxOverlaySurface.ResetCursor();
                    break;

                case 3:
                case 4:
                    Button(point, e.Code, modifiers, e.Kind == 3);
                    break;

                case 5:
                    if (e.Dx != 0 || e.Dy != 0)
                        Send(new RawMouseWheelEventArgs(_mouse, Timestamp, InputRoot!, point, new Vector(e.Dx, -e.Dy), modifiers | _buttons));
                    break;

                case 6:
                case 7:
                    Key key = LinuxOverlaySurface.MapKey(e.Code);

                    if (key == Key.None)
                        break;

                    FocusTextInput();
                    Send(new RawKeyEventArgs(Keyboard, Timestamp, InputRoot!, e.Kind == 6 ? RawKeyEventType.KeyDown : RawKeyEventType.KeyUp,
                        key, modifiers, PhysicalKey.None, null, KeyDeviceType.Keyboard));
                    break;

                case 8:
                    string text = LinuxOverlaySurface.Decode(e.Text);

                    if (text.Length == 0)
                        break;

                    FocusTextInput();
                    Send(new RawTextInputEventArgs(Keyboard, Timestamp, InputRoot!, text));
                    break;
            }
        }

        private void Button(Point point, uint code, RawInputModifiers modifiers, bool down)
        {
            (RawInputModifiers flag, RawPointerEventType press, RawPointerEventType release) = code switch
            {
                273 => (RawInputModifiers.RightMouseButton, RawPointerEventType.RightButtonDown, RawPointerEventType.RightButtonUp),
                274 => (RawInputModifiers.MiddleMouseButton, RawPointerEventType.MiddleButtonDown, RawPointerEventType.MiddleButtonUp),
                _ => (RawInputModifiers.LeftMouseButton, RawPointerEventType.LeftButtonDown, RawPointerEventType.LeftButtonUp)
            };

            if (down)
            {
                FocusRequested?.Invoke(this);
                _buttons |= flag;
                Send(new RawPointerEventArgs(_mouse, Timestamp, InputRoot!, press, point, modifiers | _buttons));
            }
            else
            {
                Send(new RawPointerEventArgs(_mouse, Timestamp, InputRoot!, release, point, modifiers | _buttons));
                _buttons &= ~flag;
            }

            UpdateCursor();
        }

        private void FocusTextInput()
        {
            if (!PreferTextInput || _root?.FocusManager is not { } focus)
                return;

            if (focus.GetFocusedElement() is TextBox { IsVisible: true })
                return;

            _content.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(box => box.IsEffectivelyVisible)?.Focus();
        }

        internal void UpdateCursor()
        {
            Visual? target = _pointer.Captured as Visual ?? _root?.InputHitTest(_lastPoint) as Visual;
            LinuxOverlaySurface.UpdateCursor(target);
        }

        public void Dispose()
        {
            TearDown();
            _mouse.Dispose();
            _pointer.Dispose();
        }

        private sealed class EglWindowInfo(IntPtr handle, PixelSize size) : EglGlPlatformSurface.IEglWindowGlPlatformSurfaceInfo
        {
            public IntPtr Handle { get; } = handle;

            public PixelSize Size { get; set; } = size;

            public double Scaling => 1;
        }

        private sealed class OverlayTopLevelImpl : ITopLevelImpl
        {
            private readonly EglWindowInfo _info;
            private readonly LinuxGpuOverlaySurface _owner;

            public OverlayTopLevelImpl(Compositor compositor, IntPtr eglWindow, PixelSize size, LinuxGpuOverlaySurface owner)
            {
                Compositor = compositor;
                _owner = owner;
                _info = new EglWindowInfo(eglWindow, size);
                Surfaces = [new EglGlPlatformSurface(_info)];
                ClientSize = new Size(size.Width, size.Height);
            }

            public void Resize(PixelSize size)
            {
                _info.Size = size;
                ClientSize = new Size(size.Width, size.Height);
                Resized?.Invoke(ClientSize, WindowResizeReason.Layout);
            }

            public Size ClientSize { get; private set; }

            public double DesktopScaling => 1;

            public double RenderScaling => 1;

            public IPlatformHandle? Handle => null;

            public IPlatformRenderSurface[] Surfaces { get; }

            public Action<RawInputEventArgs>? Input { get; set; }

            public Action<ITopLevelImpl.PaintOptions?>? Paint { get; set; }

            public Action<Size, WindowResizeReason>? Resized { get; set; }

            public Action<double>? ScalingChanged { get; set; }

            public Action<WindowTransparencyLevel>? TransparencyLevelChanged { get; set; }

            public object? PlatformSpecificSceneInfo => null;

            public Action<object?>? PlatformSpecificSceneInfoChanged { get; set; }

            public Compositor Compositor { get; }

            public Action? Closed { get; set; }

            public Action? LostFocus { get; set; }

            public WindowTransparencyLevel TransparencyLevel => WindowTransparencyLevel.Transparent;

            public AcrylicPlatformCompensationLevels AcrylicCompensationLevels => new(1, 1, 1);

            public IInputRoot? InputRoot { get; private set; }

            public void SetInputRoot(IInputRoot inputRoot) => InputRoot = inputRoot;

            public Point PointToClient(PixelPoint point) => new(point.X, point.Y);

            public PixelPoint PointToScreen(Point point) => new((int)point.X, (int)point.Y);

            public void SetCursor(ICursorImpl? cursor) => Dispatcher.UIThread.Post(_owner.UpdateCursor, DispatcherPriority.Input);

            public IPopupImpl? CreatePopup() => null;

            public void SetTransparencyLevelHint(IReadOnlyList<WindowTransparencyLevel> transparencyLevels) { }

            public void SetFrameThemeVariant(PlatformThemeVariant? themeVariant) { }

            public object? TryGetFeature(Type featureType) =>
                featureType == typeof(Avalonia.Input.Platform.IClipboard)
                || featureType == typeof(Avalonia.Platform.Storage.ILauncher)
                || featureType == typeof(Avalonia.Platform.Storage.IStorageProvider)
                    ? _owner._window.PlatformImpl?.TryGetFeature(featureType)
                    : null;

            private bool _disposed;

            public void Dispose()
            {
                if (_disposed)
                    return;

                _disposed = true;
                Closed?.Invoke();
            }
        }
    }
}
