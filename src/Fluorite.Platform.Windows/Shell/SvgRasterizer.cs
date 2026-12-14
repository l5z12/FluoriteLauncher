using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Fluorite.Platform.Windows.Shell;

/// <summary>
/// Rasterizes an SVG document into premultiplied BGRA8 pixels via Direct2D (<c>ID2D1DeviceContext5::CreateSvgDocument</c>)
/// and WIC, so built-in and custom SVG icons render vector-sharp into shortcut <c>.ico</c> files with no extra dependencies.
/// </summary>
[SupportedOSPlatform("windows10.0.19041.0")]
public static unsafe partial class SvgRasterizer
{
    private const uint CLSCTX_INPROC_SERVER = 1;
    private const uint COINIT_MULTITHREADED = 0;
    private const int S_OK = 0;
    private const int S_FALSE = 1;
    private const uint WICBitmapCacheOnDemand = 1;
    private const uint D2D1_FACTORY_TYPE_SINGLE_THREADED = 0;
    private const uint D2D1_RENDER_TARGET_TYPE_DEFAULT = 0;
    private const uint DXGI_FORMAT_B8G8R8A8_UNORM = 87;
    private const uint D2D1_ALPHA_MODE_PREMULTIPLIED = 1;

    private static readonly Guid s_clsidWicImagingFactory2 = new("317d06e8-5f24-433d-bdf7-79ce68d8abc2");
    private static readonly Guid s_iidWicImagingFactory = new("ec5ec8a9-c395-4314-9c77-54d7a935ff70");
    private static readonly Guid s_wicPixelFormat32bppPbgra = new("6fddc324-4e03-4bfe-b185-3d77768dc910");
    private static readonly Guid s_iidD2D1Factory = new("06152247-6f50-465a-9245-118bfd3b6007");
    private static readonly Guid s_iidD2D1DeviceContext5 = new("7836d248-68cc-4df6-b9e8-de991bf62eb7");
    private static readonly Guid s_iidDWriteFactory = new("b859ee5a-d838-4b5b-a2e8-1adc7d93db48");

    private const uint DWRITE_FACTORY_TYPE_SHARED = 0;
    private const uint DWRITE_FONT_WEIGHT_SEMI_BOLD = 600;
    private const uint DWRITE_FONT_STYLE_NORMAL = 0;
    private const uint DWRITE_FONT_STRETCH_NORMAL = 5;
    private const uint DWRITE_TEXT_ALIGNMENT_CENTER = 2;
    private const uint DWRITE_PARAGRAPH_ALIGNMENT_CENTER = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct D2D1PixelFormat
    {
        public uint Format;
        public uint AlphaMode;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D2D1RenderTargetProperties
    {
        public uint Type;
        public D2D1PixelFormat PixelFormat;
        public float DpiX;
        public float DpiY;
        public uint Usage;
        public uint MinLevel;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D2D1SizeF
    {
        public float Width;
        public float Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D2D1ColorF
    {
        public float R, G, B, A;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D2D1RectF
    {
        public float Left, Top, Right, Bottom;
    }

    /// <summary>
    /// Renders <paramref name="svgBytes"/> into a <paramref name="size"/> × <paramref name="size"/> premultiplied BGRA8
    /// pixel buffer, or returns <c>null</c> if Direct2D cannot parse or render the SVG.
    /// </summary>
    public static byte[]? RenderPremultipliedBgra(ReadOnlySpan<byte> svgBytes, int size)
    {
        if (svgBytes.IsEmpty || size is < 1 or > 1024)
            return null;

        var coInit = CoInitializeEx(null, COINIT_MULTITHREADED);
        var uninit = coInit is S_OK or S_FALSE;

        void* wicFactory = null;
        void* wicBitmap = null;
        void* d2dFactory = null;
        void* renderTarget = null;
        void* dc5 = null;
        void* stream = null;
        void* svgDoc = null;
        void* root = null;

        try
        {
            var clsid = s_clsidWicImagingFactory2;
            var iidWic = s_iidWicImagingFactory;
            if (CoCreateInstance(&clsid, null, CLSCTX_INPROC_SERVER, &iidWic, &wicFactory) < 0 || wicFactory is null)
                return null;

            // IWICImagingFactory::CreateBitmap (vtable[17])
            var pbgra = s_wicPixelFormat32bppPbgra;
            var createBitmap = (delegate* unmanaged[Stdcall]<void*, uint, uint, Guid*, uint, void**, int>)Vtbl(wicFactory)[17];
            if (createBitmap(wicFactory, (uint)size, (uint)size, &pbgra, WICBitmapCacheOnDemand, &wicBitmap) < 0 || wicBitmap is null)
                return null;

            var iidFactory = s_iidD2D1Factory;
            if (D2D1CreateFactory(D2D1_FACTORY_TYPE_SINGLE_THREADED, &iidFactory, null, &d2dFactory) < 0 || d2dFactory is null)
                return null;

            // ID2D1Factory::CreateWicBitmapRenderTarget (vtable[13])
            var props = new D2D1RenderTargetProperties
            {
                Type = D2D1_RENDER_TARGET_TYPE_DEFAULT,
                PixelFormat = new D2D1PixelFormat { Format = DXGI_FORMAT_B8G8R8A8_UNORM, AlphaMode = D2D1_ALPHA_MODE_PREMULTIPLIED },
                DpiX = 96f,
                DpiY = 96f,
            };
            var createRt = (delegate* unmanaged[Stdcall]<void*, void*, D2D1RenderTargetProperties*, void**, int>)Vtbl(d2dFactory)[13];
            if (createRt(d2dFactory, wicBitmap, &props, &renderTarget) < 0 || renderTarget is null)
                return null;

            // IUnknown::QueryInterface (vtable[0]) for ID2D1DeviceContext5
            var iidDc5 = s_iidD2D1DeviceContext5;
            var qi = (delegate* unmanaged[Stdcall]<void*, Guid*, void**, int>)Vtbl(renderTarget)[0];
            if (qi(renderTarget, &iidDc5, &dc5) < 0 || dc5 is null)
                return null;

            fixed (byte* pSvg = svgBytes)
                stream = SHCreateMemStream(pSvg, (uint)svgBytes.Length);
            if (stream is null)
                return null;

            // ID2D1DeviceContext5::CreateSvgDocument (vtable[115])
            var viewport = new D2D1SizeF { Width = size, Height = size };
            var createSvg = (delegate* unmanaged[Stdcall]<void*, void*, D2D1SizeF, void**, int>)Vtbl(dc5)[115];
            if (createSvg(dc5, stream, viewport, &svgDoc) < 0 || svgDoc is null)
                return null;

            // ID2D1SvgDocument::GetRoot (vtable[7]): if viewBox is present, clear fixed width/height so it scales to viewport.
            var getRoot = (delegate* unmanaged[Stdcall]<void*, void**, void>)Vtbl(svgDoc)[7];
            getRoot(svgDoc, &root);
            if (root is not null)
            {
                var isSpecified = (delegate* unmanaged[Stdcall]<void*, char*, int*, int>)Vtbl(root)[19];
                var removeAttr = (delegate* unmanaged[Stdcall]<void*, char*, int>)Vtbl(root)[23];
                fixed (char* viewBox = "viewBox")
                fixed (char* width = "width")
                fixed (char* height = "height")
                {
                    if (isSpecified(root, viewBox, null) != 0)
                    {
                        _ = removeAttr(root, width);
                        _ = removeAttr(root, height);
                    }
                }
            }

            // ID2D1DeviceContext5: BeginDraw [48], Clear [47], DrawSvgDocument [116], EndDraw [49]
            var clear = (delegate* unmanaged[Stdcall]<void*, D2D1ColorF*, void>)Vtbl(dc5)[47];
            var beginDraw = (delegate* unmanaged[Stdcall]<void*, void>)Vtbl(dc5)[48];
            var endDraw = (delegate* unmanaged[Stdcall]<void*, ulong*, ulong*, int>)Vtbl(dc5)[49];
            var drawSvg = (delegate* unmanaged[Stdcall]<void*, void*, void>)Vtbl(dc5)[116];

            D2D1ColorF transparent = default;
            beginDraw(dc5);
            clear(dc5, &transparent);
            drawSvg(dc5, svgDoc);
            if (endDraw(dc5, null, null) < 0)
                return null;

            // IWICBitmapSource::CopyPixels (vtable[7])
            var stride = (uint)(size * 4);
            var pixels = new byte[stride * size];
            var copyPixels = (delegate* unmanaged[Stdcall]<void*, void*, uint, uint, byte*, int>)Vtbl(wicBitmap)[7];
            fixed (byte* pOut = pixels)
            {
                if (copyPixels(wicBitmap, null, stride, (uint)pixels.Length, pOut) < 0)
                    return null;
            }
            return pixels;
        }
        finally
        {
            Release(root);
            Release(svgDoc);
            Release(stream);
            Release(dc5);
            Release(renderTarget);
            Release(d2dFactory);
            Release(wicBitmap);
            Release(wicFactory);
            if (uninit)
                CoUninitialize();
        }
    }

    /// <summary>
    /// Renders a centered letter tile (e.g. an instance's initial) into a <paramref name="size"/> ×
    /// <paramref name="size"/> premultiplied BGRA8 buffer using Direct2D and DirectWrite.
    /// </summary>
    public static byte[]? RenderLetterTilePremultipliedBgra(
        string text,
        int size,
        (byte R, byte G, byte B)? background,
        (byte R, byte G, byte B) foreground)
    {
        if (string.IsNullOrEmpty(text) || size is < 1 or > 1024)
            return null;

        var coInit = CoInitializeEx(null, COINIT_MULTITHREADED);
        var uninit = coInit is S_OK or S_FALSE;

        void* wicFactory = null;
        void* wicBitmap = null;
        void* d2dFactory = null;
        void* renderTarget = null;
        void* dwriteFactory = null;
        void* textFormat = null;
        void* brush = null;

        try
        {
            var clsid = s_clsidWicImagingFactory2;
            var iidWic = s_iidWicImagingFactory;
            if (CoCreateInstance(&clsid, null, CLSCTX_INPROC_SERVER, &iidWic, &wicFactory) < 0 || wicFactory is null)
                return null;

            var pbgra = s_wicPixelFormat32bppPbgra;
            var createBitmap = (delegate* unmanaged[Stdcall]<void*, uint, uint, Guid*, uint, void**, int>)Vtbl(wicFactory)[17];
            if (createBitmap(wicFactory, (uint)size, (uint)size, &pbgra, WICBitmapCacheOnDemand, &wicBitmap) < 0 || wicBitmap is null)
                return null;

            var iidFactory = s_iidD2D1Factory;
            if (D2D1CreateFactory(D2D1_FACTORY_TYPE_SINGLE_THREADED, &iidFactory, null, &d2dFactory) < 0 || d2dFactory is null)
                return null;

            var props = new D2D1RenderTargetProperties
            {
                Type = D2D1_RENDER_TARGET_TYPE_DEFAULT,
                PixelFormat = new D2D1PixelFormat { Format = DXGI_FORMAT_B8G8R8A8_UNORM, AlphaMode = D2D1_ALPHA_MODE_PREMULTIPLIED },
                DpiX = 96f,
                DpiY = 96f,
            };
            var createRt = (delegate* unmanaged[Stdcall]<void*, void*, D2D1RenderTargetProperties*, void**, int>)Vtbl(d2dFactory)[13];
            if (createRt(d2dFactory, wicBitmap, &props, &renderTarget) < 0 || renderTarget is null)
                return null;

            var iidDWrite = s_iidDWriteFactory;
            if (DWriteCreateFactory(DWRITE_FACTORY_TYPE_SHARED, &iidDWrite, &dwriteFactory) < 0 || dwriteFactory is null)
                return null;

            // IDWriteFactory::CreateTextFormat (vtable[15])
            var createTextFormat = (delegate* unmanaged[Stdcall]<void*, char*, void*, uint, uint, uint, float, char*, void**, int>)Vtbl(dwriteFactory)[15];
            fixed (char* font = "Segoe UI")
            fixed (char* locale = "en-US")
            {
                if (createTextFormat(dwriteFactory, font, null, DWRITE_FONT_WEIGHT_SEMI_BOLD, DWRITE_FONT_STYLE_NORMAL, DWRITE_FONT_STRETCH_NORMAL, size * 0.52f, locale, &textFormat) < 0 || textFormat is null)
                    return null;
            }

            // IDWriteTextFormat: SetTextAlignment [3], SetParagraphAlignment [4]
            var setAlign = (delegate* unmanaged[Stdcall]<void*, uint, int>)Vtbl(textFormat)[3];
            var setParaAlign = (delegate* unmanaged[Stdcall]<void*, uint, int>)Vtbl(textFormat)[4];
            _ = setAlign(textFormat, DWRITE_TEXT_ALIGNMENT_CENTER);
            _ = setParaAlign(textFormat, DWRITE_PARAGRAPH_ALIGNMENT_CENTER);

            // ID2D1RenderTarget::CreateSolidColorBrush (vtable[8])
            var fg = new D2D1ColorF { R = foreground.R / 255f, G = foreground.G / 255f, B = foreground.B / 255f, A = 1f };
            var createBrush = (delegate* unmanaged[Stdcall]<void*, D2D1ColorF*, void*, void**, int>)Vtbl(renderTarget)[8];
            if (createBrush(renderTarget, &fg, null, &brush) < 0 || brush is null)
                return null;

            // ID2D1RenderTarget: DrawText [27], Clear [47], BeginDraw [48], EndDraw [49]
            var drawText = (delegate* unmanaged[Stdcall]<void*, char*, uint, void*, D2D1RectF*, void*, uint, uint, void>)Vtbl(renderTarget)[27];
            var clear = (delegate* unmanaged[Stdcall]<void*, D2D1ColorF*, void>)Vtbl(renderTarget)[47];
            var beginDraw = (delegate* unmanaged[Stdcall]<void*, void>)Vtbl(renderTarget)[48];
            var endDraw = (delegate* unmanaged[Stdcall]<void*, ulong*, ulong*, int>)Vtbl(renderTarget)[49];

            var bg = background is { } b
                ? new D2D1ColorF { R = b.R / 255f, G = b.G / 255f, B = b.B / 255f, A = 1f }
                : default;
            var rect = new D2D1RectF { Left = 0, Top = 0, Right = size, Bottom = size };

            beginDraw(renderTarget);
            clear(renderTarget, &bg);
            fixed (char* pText = text)
                drawText(renderTarget, pText, (uint)text.Length, textFormat, &rect, brush, 0, 0);
            if (endDraw(renderTarget, null, null) < 0)
                return null;

            var stride = (uint)(size * 4);
            var pixels = new byte[stride * size];
            var copyPixels = (delegate* unmanaged[Stdcall]<void*, void*, uint, uint, byte*, int>)Vtbl(wicBitmap)[7];
            fixed (byte* pOut = pixels)
            {
                if (copyPixels(wicBitmap, null, stride, (uint)pixels.Length, pOut) < 0)
                    return null;
            }
            return pixels;
        }
        finally
        {
            Release(brush);
            Release(textFormat);
            Release(dwriteFactory);
            Release(renderTarget);
            Release(d2dFactory);
            Release(wicBitmap);
            Release(wicFactory);
            if (uninit)
                CoUninitialize();
        }
    }

    private static void** Vtbl(void* comObj) => *(void***)comObj;

    private static void Release(void* comObj)
    {
        if (comObj is null)
            return;
        var release = (delegate* unmanaged[Stdcall]<void*, uint>)Vtbl(comObj)[2];
        _ = release(comObj);
    }

    [LibraryImport("ole32.dll")]
    private static partial int CoInitializeEx(void* pvReserved, uint dwCoInit);

    [LibraryImport("ole32.dll")]
    private static partial void CoUninitialize();

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(Guid* rclsid, void* pUnkOuter, uint dwClsContext, Guid* riid, void** ppv);

    [LibraryImport("d2d1.dll")]
    private static partial int D2D1CreateFactory(uint factoryType, Guid* riid, void* pFactoryOptions, void** ppIFactory);

    [LibraryImport("shlwapi.dll")]
    private static partial void* SHCreateMemStream(byte* pInit, uint cbInit);

    [LibraryImport("dwrite.dll")]
    private static partial int DWriteCreateFactory(uint factoryType, Guid* iid, void** factory);
}
