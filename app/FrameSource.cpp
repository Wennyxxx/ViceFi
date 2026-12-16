// Capture the caller's own borderless web surface only, never the desktop.
// Windows 10 1903+, x64. No OS settings or capture permission overrides.
#define NOMINMAX
#include <windows.h>
#include <d3d11.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Graphics.Capture.h>
#include <winrt/Windows.Graphics.DirectX.Direct3D11.h>
#include <windows.graphics.capture.interop.h>
#include <windows.graphics.directx.direct3d11.interop.h>
#include <cstdint>
#include <cstring>
using namespace winrt;
using namespace winrt::Windows::Graphics::Capture;
using namespace winrt::Windows::Graphics::DirectX;
using namespace winrt::Windows::Graphics::DirectX::Direct3D11;
static constexpr UINT W=512,H=1024;
struct View {
    com_ptr<ID3D11Device> device;
    com_ptr<ID3D11DeviceContext> context;
    com_ptr<ID3D11Texture2D> staging;
    GraphicsCaptureItem item{nullptr};
    Direct3D11CaptureFramePool pool{nullptr};
    GraphicsCaptureSession session{nullptr};
    View(HWND window) {
        DWORD pid=0;GetWindowThreadProcessId(window,&pid);
        if(!pid||pid!=GetCurrentProcessId()||!GraphicsCaptureSession::IsSupported())throw 1;
        auto factory=get_activation_factory<GraphicsCaptureItem,IGraphicsCaptureItemInterop>();
        check_hresult(factory->CreateForWindow(window,guid_of<GraphicsCaptureItem>(),put_abi(item)));
        auto size=item.Size();if(size.Width!=W||size.Height!=H)throw 2;
        check_hresult(D3D11CreateDevice(nullptr,D3D_DRIVER_TYPE_HARDWARE,nullptr,
            D3D11_CREATE_DEVICE_BGRA_SUPPORT,nullptr,0,D3D11_SDK_VERSION,device.put(),nullptr,context.put()));
        com_ptr<::IInspectable> inspect;
        check_hresult(CreateDirect3D11DeviceFromDXGIDevice(device.as<IDXGIDevice>().get(),inspect.put()));
        auto gpu=inspect.as<IDirect3DDevice>();
        pool=Direct3D11CaptureFramePool::CreateFreeThreaded(gpu,DirectXPixelFormat::B8G8R8A8UIntNormalized,2,size);
        session=pool.CreateCaptureSession(item);
        try{session.IsCursorCaptureEnabled(false);}catch(...){}
        D3D11_TEXTURE2D_DESC desc={};
        desc.Width=W;desc.Height=H;desc.MipLevels=desc.ArraySize=desc.SampleDesc.Count=1;
        desc.Format=DXGI_FORMAT_B8G8R8A8_UNORM;desc.Usage=D3D11_USAGE_STAGING;desc.CPUAccessFlags=D3D11_CPU_ACCESS_READ;
        check_hresult(device->CreateTexture2D(&desc,nullptr,staging.put()));
        session.StartCapture();
    }
    int copy(unsigned char *dst){
        auto frame=pool.TryGetNextFrame();if(!frame)return 0;
        if(auto next=pool.TryGetNextFrame())frame=std::move(next);
        auto sz=frame.ContentSize();if(sz.Width!=W||sz.Height!=H)return -2;
        auto access=frame.Surface().as<::Windows::Graphics::DirectX::Direct3D11::IDirect3DDxgiInterfaceAccess>();
        com_ptr<ID3D11Texture2D> texture;
        check_hresult(access->GetInterface(__uuidof(ID3D11Texture2D),texture.put_void()));
        context->CopyResource(staging.get(),texture.get());
        D3D11_MAPPED_SUBRESOURCE map{};
        check_hresult(context->Map(staging.get(),0,D3D11_MAP_READ,0,&map));
        for(UINT y=0;y<H;y++)std::memcpy(dst+y*W*4,static_cast<unsigned char*>(map.pData)+y*map.RowPitch,W*4);
        context->Unmap(staging.get(),0);return 1;
    }
    ~View(){try{if(session)session.Close();if(pool)pool.Close();}catch(...){}}
};
extern "C" __declspec(dllexport) View *BeginView(HWND w) noexcept{
    try{return new View(w);}catch(...){return nullptr;}
}
extern "C" __declspec(dllexport) int NextView(View *v,unsigned char *out,int n) noexcept{
    if(!v||!out||n!=W*H*4)return -1;
    try{return v->copy(out);}catch(...){return -1;}
}
extern "C" __declspec(dllexport) void EndView(View *v) noexcept{delete v;}

// Called by the supported iFruitDeck callback, on a dedicated host thread;
// never from DllMain. Only the fixed, adjacent, managed viewer is accepted.
#include <metahost.h>
#include <string>
extern "C" __declspec(dllexport) int WINAPI RunDeck(unsigned long long session) noexcept {
    try {
        HMODULE module=nullptr;
        if(!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS|GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
             reinterpret_cast<LPCWSTR>(&RunDeck), &module))return -10;
        std::wstring path(32768,0);
        DWORD n=GetModuleFileNameW(module,path.data(),static_cast<DWORD>(path.size()));
        if(!n||n>=path.size())return -11;
        path.resize(n);
        auto slash=path.find_last_of(L"\\/");
        if(slash==std::wstring::npos)return -12;
        path.resize(slash+1);
        path+=L"Browser.dll";
        if(GetFileAttributesW(path.c_str())==INVALID_FILE_ATTRIBUTES)return -13;
        winrt::com_ptr<ICLRMetaHost> meta;
        winrt::com_ptr<ICLRRuntimeInfo> runtime;
        winrt::com_ptr<ICLRRuntimeHost> host;
        winrt::check_hresult(CLRCreateInstance(CLSID_CLRMetaHost,IID_ICLRMetaHost,meta.put_void()));
        winrt::check_hresult(meta->GetRuntime(L"v4.0.30319",IID_ICLRRuntimeInfo,runtime.put_void()));
        BOOL ok=FALSE;
        winrt::check_hresult(runtime->IsLoadable(&ok));if(!ok)return -14;
        winrt::check_hresult(runtime->GetInterface(CLSID_CLRRuntimeHost,IID_ICLRRuntimeHost,host.put_void()));
        winrt::check_hresult(host->Start());
        DWORD result=0;
        auto id=std::to_wstring(session);
        winrt::check_hresult(host->ExecuteInDefaultAppDomain(path.c_str(),L"Deck.Entry",L"Run",id.c_str(),&result));
        return static_cast<int>(result);
    }catch(winrt::hresult_error const& ex){return ex.code().value;}catch(...){return -15;}
}
