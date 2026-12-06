#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <d3d11.h>
#include <roapi.h>
#include <windows.graphics.capture.interop.h>
#include <windows.graphics.directx.direct3d11.interop.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Foundation.Metadata.h>
#include <winrt/Windows.Graphics.Capture.h>
#include <winrt/Windows.Graphics.DirectX.Direct3D11.h>
#include <algorithm>
#include <cstdint>
#include <cstring>
#include <memory>

using namespace winrt;
using winrt::Windows::Graphics::SizeInt32;
using winrt::Windows::Graphics::Capture::Direct3D11CaptureFrame;
using winrt::Windows::Graphics::Capture::Direct3D11CaptureFramePool;
using winrt::Windows::Graphics::Capture::GraphicsCaptureItem;
using winrt::Windows::Graphics::Capture::GraphicsCaptureSession;
using winrt::Windows::Graphics::DirectX::DirectXPixelFormat;
using winrt::Windows::Graphics::DirectX::Direct3D11::IDirect3DDevice;

namespace
{
    struct Apartment
    {
        const HRESULT result = RoInitialize(RO_INIT_MULTITHREADED);
        Apartment() { if (result != RPC_E_CHANGED_MODE) check_hresult(result); }
        ~Apartment() { if (SUCCEEDED(result)) RoUninitialize(); }
    };

    struct Capture
    {
        com_ptr<ID3D11Device> device;
        com_ptr<ID3D11DeviceContext> context;
        com_ptr<ID3D11Texture2D> staging;
        IDirect3DDevice runtimeDevice{nullptr};
        Direct3D11CaptureFramePool pool{nullptr};
        GraphicsCaptureSession session{nullptr};
        SizeInt32 frameSize{};
        Direct3D11CaptureFrame pending{nullptr};
    };

    constexpr auto captureFormat = DirectXPixelFormat::B8G8R8A8UIntNormalized;

    SizeInt32 UpdateFrame(Capture& capture)
    {
        auto frame = capture.pool.TryGetNextFrame();
        if (!frame) return {};
        // The pool holds two buffers. Consume the most recent available frame.
        if (auto next = capture.pool.TryGetNextFrame()) frame = std::move(next);
        auto size = frame.ContentSize();
        if (size.Width < 1 || size.Height < 1) return {};
        if (size.Width != capture.frameSize.Width || size.Height != capture.frameSize.Height)
        {
            frame = nullptr;
            capture.pool.Recreate(capture.runtimeDevice, captureFormat, 2, size);
            capture.frameSize = size;
            return {};
        }
        capture.pending = std::move(frame);
        return size;
    }
}

extern "C" __declspec(dllexport) HRESULT __cdecl WindowCaptureOpen(HWND window, Capture** output) noexcept
{
    *output = nullptr;
    try
    {
        Apartment apartment;
        if (!GraphicsCaptureSession::IsSupported()) return E_NOTIMPL;
        auto capture = std::make_unique<Capture>();
        auto interop = get_activation_factory<GraphicsCaptureItem, IGraphicsCaptureItemInterop>();
        GraphicsCaptureItem item{nullptr};
        check_hresult(interop->CreateForWindow(window, guid_of<GraphicsCaptureItem>(), put_abi(item)));
        UINT flags = D3D11_CREATE_DEVICE_BGRA_SUPPORT;
        HRESULT result = D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, flags, nullptr, 0,
            D3D11_SDK_VERSION, capture->device.put(), nullptr, capture->context.put());
        if (FAILED(result))
        {
            capture->device = nullptr;
            capture->context = nullptr;
            check_hresult(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_WARP, nullptr, flags, nullptr, 0,
                D3D11_SDK_VERSION, capture->device.put(), nullptr, capture->context.put()));
        }
        auto dxgi = capture->device.as<IDXGIDevice>();
        com_ptr<::IInspectable> inspectable;
        check_hresult(CreateDirect3D11DeviceFromDXGIDevice(dxgi.get(), inspectable.put()));
        capture->runtimeDevice = inspectable.as<IDirect3DDevice>();
        capture->frameSize = item.Size();
        capture->pool = Direct3D11CaptureFramePool::CreateFreeThreaded(capture->runtimeDevice, captureFormat, 2, capture->frameSize);
        capture->session = capture->pool.CreateCaptureSession(item);
        using winrt::Windows::Foundation::Metadata::ApiInformation;
        constexpr wchar_t sessionType[] = L"Windows.Graphics.Capture.GraphicsCaptureSession";
        if (ApiInformation::IsPropertyPresent(sessionType, L"MinUpdateInterval"))
            capture->session.MinUpdateInterval(std::chrono::milliseconds(200));
        capture->session.StartCapture();
        *output = capture.release();
        return S_OK;
    }
    catch (...) { return to_hresult(); }
}

extern "C" __declspec(dllexport) HRESULT __cdecl WindowCaptureNext(Capture* capture, int* width, int* height) noexcept
{
    try
    {
        Apartment apartment;
        capture->pending = nullptr;
        auto size = UpdateFrame(*capture);
        *width = size.Width;
        *height = size.Height;
        return capture->pending ? S_OK : S_FALSE;
    }
    catch (...) { return to_hresult(); }
}

extern "C" __declspec(dllexport) HRESULT __cdecl WindowCaptureRead(Capture* capture, int x, int y, int width, int height,
    unsigned char* output, int stride) noexcept
{
    try
    {
        Apartment apartment;
        auto frame = std::exchange(capture->pending, nullptr);
        if (!frame || x < 0 || y < 0 || width <= 0 || height <= 0 ||
            x + width > capture->frameSize.Width || y + height > capture->frameSize.Height || stride < width * 4)
            return E_INVALIDARG;
        auto access = frame.Surface().as<::Windows::Graphics::DirectX::Direct3D11::IDirect3DDxgiInterfaceAccess>();
        com_ptr<ID3D11Texture2D> source;
        check_hresult(access->GetInterface(__uuidof(ID3D11Texture2D), source.put_void()));
        D3D11_TEXTURE2D_DESC sourceSize{};
        source->GetDesc(&sourceSize);
        if (static_cast<UINT>(x + width) > sourceSize.Width || static_cast<UINT>(y + height) > sourceSize.Height) return E_BOUNDS;

        D3D11_TEXTURE2D_DESC desc{};
        if (capture->staging) capture->staging->GetDesc(&desc);
        if (desc.Width != static_cast<UINT>(width) || desc.Height != static_cast<UINT>(height))
        {
            capture->staging = nullptr;
            desc.Width = width;
            desc.Height = height;
            desc.MipLevels = desc.ArraySize = 1;
            desc.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
            desc.SampleDesc.Count = 1;
            desc.Usage = D3D11_USAGE_STAGING;
            desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
            check_hresult(capture->device->CreateTexture2D(&desc, nullptr, capture->staging.put()));
        }
        const D3D11_BOX area{static_cast<UINT>(x), static_cast<UINT>(y), 0,
            static_cast<UINT>(x + width), static_cast<UINT>(y + height), 1};
        capture->context->CopySubresourceRegion(capture->staging.get(), 0, 0, 0, 0, source.get(), 0, &area);
        D3D11_MAPPED_SUBRESOURCE mapped{};
        check_hresult(capture->context->Map(capture->staging.get(), 0, D3D11_MAP_READ, 0, &mapped));
        for (int row = 0; row < height; row++)
            std::memcpy(output + static_cast<size_t>(row) * stride,
                static_cast<const unsigned char*>(mapped.pData) + static_cast<size_t>(row) * mapped.RowPitch,
                static_cast<size_t>(width) * 4);
        capture->context->Unmap(capture->staging.get(), 0);
        return S_OK;
    }
    catch (...) { return to_hresult(); }
}

extern "C" __declspec(dllexport) void __cdecl WindowCaptureClose(Capture* handle) noexcept
{
    std::unique_ptr<Capture> capture(handle);
    try
    {
        Apartment apartment;
        capture->pending = nullptr;
        if (capture->session) capture->session.Close();
        if (capture->pool) capture->pool.Close();
        capture.reset();
    }
    catch (...) {}
}
