#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <d3d11.h>
#include <dxgi1_3.h>
#include <dcomp.h>
#include <d3dcompiler.h>
#include <wrl/client.h>
#include <chrono>
#include <cstdio>
#include <cstring>
#include <cwchar>
#include <stdexcept>
using Microsoft::WRL::ComPtr;
static void check(HRESULT hr) { if (FAILED(hr)) { char msg[64]; sprintf_s(msg, "HRESULT 0x%08lX", static_cast<unsigned long>(hr)); throw std::runtime_error(msg); } }
static LRESULT CALLBACK wndproc(HWND h, UINT m, WPARAM w, LPARAM l) {
    if (m == WM_DESTROY) { PostQuitMessage(0); return 0; }
    return DefWindowProcW(h,m,w,l);
}
static ComPtr<ID3DBlob> compile(const char* src, const char* entry, const char* target) {
    ComPtr<ID3DBlob> code, err;
    HRESULT hr = D3DCompile(src, strlen(src), nullptr, nullptr, nullptr, entry, target, D3DCOMPILE_OPTIMIZATION_LEVEL3, 0, &code, &err);
    if (FAILED(hr) && err) fprintf(stderr, "%s\n", static_cast<const char*>(err->GetBufferPointer()));
    check(hr); return code;
}
int main() {
    HWND hwnd = nullptr;
    try {
        WNDCLASSW cls{}; cls.lpfnWndProc = wndproc; cls.hInstance = GetModuleHandleW(nullptr); cls.lpszClassName = L"LiquidGlassDCompProbe";
        if (!RegisterClassW(&cls)) throw std::runtime_error("RegisterClassW");
        hwnd = CreateWindowExW(WS_EX_NOREDIRECTIONBITMAP, cls.lpszClassName, L"DirectComposition standalone probe",
            WS_OVERLAPPED | WS_CAPTION | WS_SYSMENU, CW_USEDEFAULT, CW_USEDEFAULT, 740, 540, nullptr, nullptr, cls.hInstance, nullptr);
        if (!hwnd) throw std::runtime_error("CreateWindowExW");
        ComPtr<ID3D11Device> device; ComPtr<ID3D11DeviceContext> ctx;
        check(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, D3D11_CREATE_DEVICE_BGRA_SUPPORT, nullptr, 0, D3D11_SDK_VERSION, &device, nullptr, &ctx));
        ComPtr<IDXGIDevice> dxgi; check(device.As(&dxgi));
        ComPtr<IDXGIAdapter> adapter; check(dxgi->GetAdapter(&adapter));
        ComPtr<IDXGIFactory2> factory; check(adapter->GetParent(IID_PPV_ARGS(&factory)));
        DXGI_SWAP_CHAIN_DESC1 desc{}; desc.Width=700; desc.Height=479; desc.Format=DXGI_FORMAT_B8G8R8A8_UNORM;
        desc.SampleDesc.Count=1; desc.BufferUsage=DXGI_USAGE_RENDER_TARGET_OUTPUT; desc.BufferCount=2;
        desc.SwapEffect=DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL; desc.Scaling=DXGI_SCALING_STRETCH; desc.AlphaMode=DXGI_ALPHA_MODE_PREMULTIPLIED;
        ComPtr<IDXGISwapChain1> chain; check(factory->CreateSwapChainForComposition(device.Get(), &desc, nullptr, &chain));
        ComPtr<IDCompositionDevice> comp; check(DCompositionCreateDevice(dxgi.Get(), IID_PPV_ARGS(&comp)));
        ComPtr<IDCompositionTarget> target; ComPtr<IDCompositionVisual> visual;
        check(comp->CreateTargetForHwnd(hwnd, TRUE, &target)); check(comp->CreateVisual(&visual));
        check(visual->SetContent(chain.Get())); check(target->SetRoot(visual.Get())); check(comp->Commit());
        ComPtr<ID3D11Texture2D> back; check(chain->GetBuffer(0, IID_PPV_ARGS(&back)));
        ComPtr<ID3D11RenderTargetView> rtv; check(device->CreateRenderTargetView(back.Get(), nullptr, &rtv));
        const char* shader=R"(
cbuffer T:register(b0){float t;float3 pad;}
float4 vs(uint id:SV_VertexID):SV_POSITION{float2 uv=float2((id<<1)&2,id&2);return float4(uv*float2(2,-2)+float2(-1,1),0,1);}
float4 ps(float4 p:SV_POSITION):SV_TARGET{float s=step(.5,frac((p.y+t*720)/48));float a=.85;return float4(lerp(float3(.13,.21,.35),float3(.65,.8,.95),s)*a,a);}
)";
        auto vsCode=compile(shader,"vs","vs_5_0"), psCode=compile(shader,"ps","ps_5_0");
        ComPtr<ID3D11VertexShader> vs; ComPtr<ID3D11PixelShader> ps;
        check(device->CreateVertexShader(vsCode->GetBufferPointer(),vsCode->GetBufferSize(),nullptr,&vs));
        check(device->CreatePixelShader(psCode->GetBufferPointer(),psCode->GetBufferSize(),nullptr,&ps));
        D3D11_BUFFER_DESC cb{}; cb.ByteWidth=16; cb.Usage=D3D11_USAGE_DEFAULT; cb.BindFlags=D3D11_BIND_CONSTANT_BUFFER;
        ComPtr<ID3D11Buffer> constants; check(device->CreateBuffer(&cb,nullptr,&constants));
        D3D11_VIEWPORT viewport{0,0,700,479,0,1}; ctx->RSSetViewports(1,&viewport);
        ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST); ctx->VSSetShader(vs.Get(),nullptr,0); ctx->PSSetShader(ps.Get(),nullptr,0);
        ctx->PSSetConstantBuffers(0,1,constants.GetAddressOf());
        ShowWindow(hwnd,SW_SHOW);
        using clock=std::chrono::steady_clock; auto start=clock::now(), sample=start; unsigned frames=0;
        MSG msg{}; bool running=true;
        while(running) {
            while(PeekMessageW(&msg,nullptr,0,0,PM_REMOVE)) { if(msg.message==WM_QUIT){running=false;break;} TranslateMessage(&msg);DispatchMessageW(&msg); }
            if(!running)break;
            if(IsIconic(hwnd)){Sleep(50);continue;}
            float time[4]={std::chrono::duration<float>(clock::now()-start).count(),0,0,0}; ctx->UpdateSubresource(constants.Get(),0,nullptr,time,0,0);
            ctx->OMSetRenderTargets(1,rtv.GetAddressOf(),nullptr);ctx->Draw(3,0);
            HRESULT hr=chain->Present(1,0);check(hr); if(hr==DXGI_STATUS_OCCLUDED){Sleep(50);continue;}
            ++frames; double seconds=std::chrono::duration<double>(clock::now()-sample).count();
            if(seconds>=1){wchar_t title[128];swprintf_s(title,L"DirectComposition probe | %.1f Present calls/s | 720 px/s",frames/seconds);SetWindowTextW(hwnd,title);frames=0;sample=clock::now();}
        }
        // All rendering stops before releasing the composition target.
        ctx->ClearState();ctx->Flush();return 0;
    } catch(const std::exception& e){fprintf(stderr,"Probe failed: %s\n",e.what());if(hwnd&&IsWindow(hwnd))DestroyWindow(hwnd);return 1;}
}
