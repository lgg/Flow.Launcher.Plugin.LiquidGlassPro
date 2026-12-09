#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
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
#include <vector>
#include <algorithm>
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
int main(int argc, char** argv) {
    HWND hwnd = nullptr; HANDLE latency = nullptr;
    bool requestWaitable = false, compact = false, timed = false;
    for (int i=1;i<argc;++i) {
        if (std::strcmp(argv[i],"--waitable")==0) requestWaitable=true;
        else if (std::strcmp(argv[i],"--compact")==0) compact=true;
        else if (std::strcmp(argv[i],"--benchmark")==0) timed=true;
        else { fprintf(stderr,"Usage: DirectCompositionProbe [--waitable] [--compact] [--benchmark]\n"); return 2; }
    }
    const UINT width=712, height=compact?131:479;
    try {
        WNDCLASSW cls{}; cls.lpfnWndProc = wndproc; cls.hInstance = GetModuleHandleW(nullptr); cls.lpszClassName = L"LiquidGlassDCompProbe";
        if (!RegisterClassW(&cls)) throw std::runtime_error("RegisterClassW");
        constexpr DWORD style=WS_OVERLAPPED | WS_CAPTION | WS_SYSMENU;
        RECT rect{0,0,static_cast<LONG>(width),static_cast<LONG>(height)};
        if(!AdjustWindowRectEx(&rect,style,FALSE,WS_EX_NOREDIRECTIONBITMAP))throw std::runtime_error("AdjustWindowRectEx");
        hwnd = CreateWindowExW(WS_EX_NOREDIRECTIONBITMAP, cls.lpszClassName, L"DirectComposition standalone probe",
            style, CW_USEDEFAULT, CW_USEDEFAULT, rect.right-rect.left, rect.bottom-rect.top, nullptr, nullptr, cls.hInstance, nullptr);
        if (!hwnd) throw std::runtime_error("CreateWindowExW");
        ComPtr<ID3D11Device> device; ComPtr<ID3D11DeviceContext> ctx;
        check(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, D3D11_CREATE_DEVICE_BGRA_SUPPORT, nullptr, 0, D3D11_SDK_VERSION, &device, nullptr, &ctx));
        ComPtr<IDXGIDevice> dxgi; check(device.As(&dxgi));
        ComPtr<IDXGIAdapter> adapter; check(dxgi->GetAdapter(&adapter));
        ComPtr<IDXGIFactory2> factory; check(adapter->GetParent(IID_PPV_ARGS(&factory)));
        DXGI_SWAP_CHAIN_DESC1 desc{}; desc.Width=width; desc.Height=height; desc.Format=DXGI_FORMAT_B8G8R8A8_UNORM;
        desc.SampleDesc.Count=1; desc.BufferUsage=DXGI_USAGE_RENDER_TARGET_OUTPUT; desc.BufferCount=2;
        desc.SwapEffect=DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL; desc.Scaling=DXGI_SCALING_STRETCH; desc.AlphaMode=DXGI_ALPHA_MODE_PREMULTIPLIED;
        if (requestWaitable) desc.Flags = DXGI_SWAP_CHAIN_FLAG_FRAME_LATENCY_WAITABLE_OBJECT;
        ComPtr<IDXGISwapChain1> chain;
        HRESULT created = factory->CreateSwapChainForComposition(device.Get(), &desc, nullptr, &chain);
        if (FAILED(created) && requestWaitable) {
            desc.Flags = 0; fprintf(stderr, "Waitable swap chain unavailable; using regular flip model.\n");
            created = factory->CreateSwapChainForComposition(device.Get(), &desc, nullptr, &chain);
        }
        check(created);
        if (desc.Flags) {
            ComPtr<IDXGISwapChain2> paced;
            if (SUCCEEDED(chain.As(&paced)) && SUCCEEDED(paced->SetMaximumFrameLatency(1)))
                latency = paced->GetFrameLatencyWaitableObject();
        }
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
        D3D11_VIEWPORT viewport{0,0,static_cast<float>(width),static_cast<float>(height),0,1}; ctx->RSSetViewports(1,&viewport);
        ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST); ctx->VSSetShader(vs.Get(),nullptr,0); ctx->PSSetShader(ps.Get(),nullptr,0);
        ctx->PSSetConstantBuffers(0,1,constants.GetAddressOf());
        ShowWindow(hwnd,SW_SHOW);
        using clock=std::chrono::steady_clock; auto start=clock::now(), sample=start; unsigned frames=0;
        MSG msg{}; bool running=true; std::vector<double> intervals; intervals.reserve(256); auto lastPresent=clock::time_point{}; std::vector<double> measured; measured.reserve(1400); unsigned measuredFrames=0; auto measuredAt=clock::time_point{};
        while(running) {
            while(PeekMessageW(&msg,nullptr,0,0,PM_REMOVE)) { if(msg.message==WM_QUIT){running=false;break;} TranslateMessage(&msg);DispatchMessageW(&msg); }
            if(!running)break;
            if(IsIconic(hwnd)){if(timed)throw std::runtime_error("Benchmark interrupted by minimize");Sleep(50);lastPresent={};continue;}
            if(latency){DWORD wait=MsgWaitForMultipleObjectsEx(1,&latency,100,QS_ALLINPUT,MWMO_INPUTAVAILABLE);if(wait==WAIT_OBJECT_0+1||wait==WAIT_TIMEOUT)continue;if(wait!=WAIT_OBJECT_0)throw std::runtime_error("Frame latency wait failed");}
            float time[4]={std::chrono::duration<float>(clock::now()-start).count(),0,0,0}; ctx->UpdateSubresource(constants.Get(),0,nullptr,time,0,0);
            ctx->OMSetRenderTargets(1,rtv.GetAddressOf(),nullptr);ctx->Draw(3,0);
            HRESULT hr=chain->Present(1,0);check(hr); if(hr==DXGI_STATUS_OCCLUDED){if(timed)throw std::runtime_error("Benchmark interrupted by occlusion");Sleep(50);continue;}
            auto now=clock::now();
            if(timed && std::chrono::duration<double>(now-start).count()>=5) {
                if(measuredAt==clock::time_point{}) measuredAt=now;
                else {
                    if(lastPresent!=clock::time_point{}) measured.push_back(std::chrono::duration<double,std::milli>(now-lastPresent).count());
                    ++measuredFrames;
                    double duration=std::chrono::duration<double>(now-measuredAt).count();
                    if(duration>=20) {
                        std::sort(measured.begin(),measured.end());
                        auto percentile=[&](size_t p){return measured.empty()?0.0:measured[(measured.size()*p-1)/100];};
                        auto longCount=std::count_if(measured.begin(),measured.end(),[](double x){return x>1000.0/30;});
                        printf("BENCHMARK %ux%u %s: %.1f Present/s; p95 %.2fms; p99 %.2fms; >33ms %lld/%zu\n",width,height,latency?"waitable":"regular",measuredFrames/duration,percentile(95),percentile(99),static_cast<long long>(longCount),measured.size());
                        break;
                    }
                }
            }
            if(lastPresent!=clock::time_point{}) intervals.push_back(std::chrono::duration<double,std::milli>(now-lastPresent).count());lastPresent=now;
            ++frames; double seconds=std::chrono::duration<double>(now-sample).count();
            if(seconds>=1){std::sort(intervals.begin(),intervals.end());double p95=intervals.empty()?0:intervals[(intervals.size()*95-1)/100];wchar_t title[160];swprintf_s(title,L"DComp | %.1f Present/s | p95 %.1f ms | %ls | 720 px/s",frames/seconds,p95,latency?L"waitable":L"regular");SetWindowTextW(hwnd,title);printf("Present/s %.1f, p95 %.2f ms\n",frames/seconds,p95);frames=0;sample=now;intervals.clear();}
        }
        // All rendering stops before releasing the composition target.
        ctx->ClearState();ctx->Flush();if(latency)CloseHandle(latency);return 0;
    } catch(const std::exception& e){fprintf(stderr,"Probe failed: %s\n",e.what());if(latency)CloseHandle(latency);if(hwnd&&IsWindow(hwnd))DestroyWindow(hwnd);return 1;}
}
