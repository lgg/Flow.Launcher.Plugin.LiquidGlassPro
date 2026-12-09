#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <d3d11.h>
#include <dxgi1_3.h>
#include <presentation.h>
#include <memory>
#include <array>
#include <fstream>
#include <psapi.h>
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
#include "EmbeddedOptics.h"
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
struct alignas(16) BlurCB { float texel[2], dir[2], radius, pad[3], map[4], half[2], pad2[2]; };
struct alignas(16) GlassCB { float size[2], padding[2], capture[2], corner, bezel, slab, index, disp, saturation, slope, intercept, rim, dim, scrim[4], sweep, intensity, width, gloss, map[4], half[2], pad[2]; };
static_assert(sizeof(BlurCB)==64 && sizeof(GlassCB)==128);
struct Target {
    ComPtr<ID3D11Texture2D> texture;
    ComPtr<ID3D11RenderTargetView> rtv;
    ComPtr<ID3D11ShaderResourceView> srv;
    UINT width{}, height{};
};
static Target makeTarget(ID3D11Device* d, UINT w, UINT h, UINT misc=0) {
    Target t{}; t.width=w; t.height=h;
    D3D11_TEXTURE2D_DESC desc{};
    desc.Width=w;desc.Height=h;desc.MipLevels=1;desc.ArraySize=1;desc.Format=DXGI_FORMAT_B8G8R8A8_UNORM;
    desc.SampleDesc.Count=1;desc.MiscFlags=misc;desc.Usage=D3D11_USAGE_DEFAULT;desc.BindFlags=D3D11_BIND_RENDER_TARGET|D3D11_BIND_SHADER_RESOURCE;
    check(d->CreateTexture2D(&desc,nullptr,&t.texture));
    check(d->CreateRenderTargetView(t.texture.Get(),nullptr,&t.rtv));
    check(d->CreateShaderResourceView(t.texture.Get(),nullptr,&t.srv));
    return t;
}
static ComPtr<ID3D11Buffer> makeBuffer(ID3D11Device* d, UINT bytes) {
    D3D11_BUFFER_DESC b{};b.ByteWidth=bytes;b.Usage=D3D11_USAGE_DEFAULT;b.BindFlags=D3D11_BIND_CONSTANT_BUFFER;
    ComPtr<ID3D11Buffer> out;check(d->CreateBuffer(&b,nullptr,&out));return out;
}
static void draw(ID3D11DeviceContext* c, Target& t, ID3D11PixelShader* ps, ID3D11Buffer* cb,
    const void* values, ID3D11ShaderResourceView* input=nullptr) {
    c->UpdateSubresource(cb,0,nullptr,values,0,0);
    D3D11_VIEWPORT vp{0,0,float(t.width),float(t.height),0,1};c->RSSetViewports(1,&vp);
    c->OMSetRenderTargets(1,t.rtv.GetAddressOf(),nullptr);c->PSSetShader(ps,nullptr,0);
    c->PSSetConstantBuffers(0,1,&cb);c->PSSetShaderResources(0,1,&input);c->Draw(3,0);
    ID3D11ShaderResourceView* empty=nullptr;c->PSSetShaderResources(0,1,&empty);c->OMSetRenderTargets(0,nullptr,nullptr);
}
#include "CompositionSwapchainBackend.h"
struct OpticalPresenter {
    ComPtr<ID3D11Device> device; ComPtr<ID3D11DeviceContext> ctx;
    ComPtr<IDXGISwapChain1> chain; ComPtr<IDCompositionDevice> comp;
    ComPtr<IDCompositionTarget> target; ComPtr<IDCompositionVisual> visual;
    ComPtr<ID3D11VertexShader> vs; ComPtr<ID3D11PixelShader> scenePs,blurPs,glassPs;
    ComPtr<ID3D11SamplerState> sampler;
    ComPtr<ID3D11Buffer> timeBuffer,blurBuffer,glassBuffer;
    Target scene{},horizontal{},vertical{},intermediate{},back{};
    BlurCB h{},v{}; GlassCB g{};
    HANDLE latency=nullptr; bool copy;
    std::unique_ptr<CompositionSwapchainBackend> modern;
    double lastRenderMs=0, lastPresentMs=0;
    UINT64 lastPresentId=0;
    OpticalPresenter(HWND hwnd,UINT width,UINT height,bool requestWaitable,bool useCopy,bool optimized,bool compositionApi=false):copy(useCopy){
        try {
        
        UINT deviceFlags=D3D11_CREATE_DEVICE_BGRA_SUPPORT;
        if(compositionApi)deviceFlags|=D3D11_CREATE_DEVICE_SINGLETHREADED|D3D11_CREATE_DEVICE_PREVENT_INTERNAL_THREADING_OPTIMIZATIONS;
        check(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, deviceFlags, nullptr, 0, D3D11_SDK_VERSION, &device, nullptr, &ctx));
        ComPtr<IDXGIDevice> dxgi; check(device.As(&dxgi));
        check(DCompositionCreateDevice(dxgi.Get(), IID_PPV_ARGS(&comp)));
        check(comp->CreateTargetForHwnd(hwnd, TRUE, &target)); check(comp->CreateVisual(&visual));
        if(compositionApi) modern=std::make_unique<CompositionSwapchainBackend>(device.Get(),comp.Get(),visual.Get(),width,height);
        else {
        ComPtr<IDXGIAdapter> adapter; check(dxgi->GetAdapter(&adapter));
        ComPtr<IDXGIFactory2> factory; check(adapter->GetParent(IID_PPV_ARGS(&factory)));
        DXGI_SWAP_CHAIN_DESC1 desc{}; desc.Width=width; desc.Height=height; desc.Format=DXGI_FORMAT_B8G8R8A8_UNORM;
        desc.SampleDesc.Count=1; desc.BufferUsage=DXGI_USAGE_RENDER_TARGET_OUTPUT; desc.BufferCount=2;
        desc.SwapEffect=DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL; desc.Scaling=DXGI_SCALING_STRETCH; desc.AlphaMode=DXGI_ALPHA_MODE_PREMULTIPLIED;
        if (requestWaitable) desc.Flags = DXGI_SWAP_CHAIN_FLAG_FRAME_LATENCY_WAITABLE_OBJECT;
        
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
        check(visual->SetContent(chain.Get()));
        back.width=width;back.height=height;
        check(chain->GetBuffer(0,IID_PPV_ARGS(&back.texture)));
        check(device->CreateRenderTargetView(back.texture.Get(),nullptr,&back.rtv));
        }
        check(target->SetRoot(visual.Get())); check(comp->Commit());
        constexpr UINT padding=32;const UINT sw=width+padding*2,sh=height+padding*2;
        scene=makeTarget(device.Get(),sw,sh);horizontal=makeTarget(device.Get(),(sw+1)/2,(sh+1)/2);vertical=makeTarget(device.Get(),(sw+1)/2,(sh+1)/2);
        if(copy)intermediate=makeTarget(device.Get(),width,height);
        const char* sceneShader=R"(
cbuffer T:register(b0){float t;float3 pad;}
float4 ps(float4 p:SV_POSITION):SV_TARGET{
    float s=step(.5,frac((p.y+t*720)/48));
    float grid=step(.88,frac((p.x+p.y*.35)/72));
    return float4(lerp(float3(.13,.21,.35),float3(.65,.8,.95),s)+grid*.04,1);
}
)";
        auto vsCode=compile(kOpticalSource,"FullscreenVS","vs_5_0"), sceneCode=compile(sceneShader,"ps","ps_5_0");
        auto blurCode=compile(kOpticalSource,"SeparableBlurPS","ps_5_0");
        auto glassCode=compile(kOpticalSource,optimized?"LiquidGlassOptimizedPS":"LiquidGlassPS","ps_5_0");
        
        check(device->CreateVertexShader(vsCode->GetBufferPointer(),vsCode->GetBufferSize(),nullptr,&vs));
        check(device->CreatePixelShader(sceneCode->GetBufferPointer(),sceneCode->GetBufferSize(),nullptr,&scenePs));
        check(device->CreatePixelShader(blurCode->GetBufferPointer(),blurCode->GetBufferSize(),nullptr,&blurPs));
        check(device->CreatePixelShader(glassCode->GetBufferPointer(),glassCode->GetBufferSize(),nullptr,&glassPs));
        timeBuffer=makeBuffer(device.Get(),16);blurBuffer=makeBuffer(device.Get(),sizeof(BlurCB));glassBuffer=makeBuffer(device.Get(),sizeof(GlassCB));
        D3D11_SAMPLER_DESC sd{};sd.Filter=D3D11_FILTER_MIN_MAG_MIP_LINEAR;sd.AddressU=sd.AddressV=sd.AddressW=D3D11_TEXTURE_ADDRESS_CLAMP;
        sd.MaxAnisotropy=1;sd.ComparisonFunc=D3D11_COMPARISON_NEVER;sd.MaxLOD=D3D11_FLOAT32_MAX;
        check(device->CreateSamplerState(&sd,&sampler));
        ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);ctx->VSSetShader(vs.Get(),nullptr,0);
        ctx->PSSetSamplers(0,1,sampler.GetAddressOf());
        h.texel[0]=1.f/sw;h.texel[1]=1.f/sh;h.dir[0]=1;h.radius=12;h.map[2]=h.map[3]=1;h.half[0]=.5f/sw;h.half[1]=.5f/sh;
        v=h;v.dir[0]=0;v.dir[1]=1;
        v.half[0]=.5f/horizontal.width;v.half[1]=.5f/horizontal.height;
        g.size[0]=float(width);g.size[1]=float(height);g.padding[0]=g.padding[1]=float(padding);g.capture[0]=float(sw);g.capture[1]=float(sh);
        g.corner=18;g.bezel=12;g.slab=7;g.index=1.5168f;g.disp=6.16f;g.saturation=1.3f;g.slope=.58f;g.intercept=.1333f;g.rim=1.19f;
        g.scrim[0]=g.scrim[1]=.1333f;g.scrim[2]=.149f;g.scrim[3]=.4f;g.sweep=.5f;g.intensity=.24f;g.width=.22f;g.gloss=.16f;
        g.map[2]=g.map[3]=1;g.half[0]=.5f/vertical.width;g.half[1]=.5f/vertical.height;

        } catch(...) { if(latency)CloseHandle(latency);latency=nullptr;throw; }
    }
    HRESULT render(float seconds,UINT sync,UINT flags){
            int slot=-1;
            if(modern){HRESULT acquired=modern->acquire(slot);if(acquired!=S_OK)return acquired;}
            auto& destination=modern?modern->slots[slot].target:back;
            auto started=std::chrono::steady_clock::now();
            float time[4]={seconds,0,0,0};
            draw(ctx.Get(),scene,scenePs.Get(),timeBuffer.Get(),time);
            draw(ctx.Get(),horizontal,blurPs.Get(),blurBuffer.Get(),&h,scene.srv.Get());
            draw(ctx.Get(),vertical,blurPs.Get(),blurBuffer.Get(),&v,horizontal.srv.Get());
            draw(ctx.Get(),copy?intermediate:destination,glassPs.Get(),glassBuffer.Get(),&g,vertical.srv.Get());
            if(copy)ctx->CopyResource(destination.texture.Get(),intermediate.texture.Get());
            auto submitted=std::chrono::steady_clock::now();
            HRESULT hr=modern?modern->present(slot,lastPresentId):chain->Present(sync,flags);
            lastRenderMs=std::chrono::duration<double,std::milli>(submitted-started).count();
            lastPresentMs=std::chrono::duration<double,std::milli>(std::chrono::steady_clock::now()-submitted).count();
            return hr;
    }
    ~OpticalPresenter(){
        if(ctx){ctx->ClearState();ctx->Flush();}
        if(target&&comp){target->SetRoot(nullptr);comp->Commit();}
        if(visual)visual->SetContent(nullptr);
        modern.reset();
        if(latency)CloseHandle(latency);
    }
    OpticalPresenter(const OpticalPresenter&)=delete;
    OpticalPresenter& operator=(const OpticalPresenter&)=delete;
};
#ifdef LG_PROBE_LIBRARY
extern "C" __declspec(dllexport) void* __cdecl LGProbeCreate(HWND hwnd, int width,int height,int optimized){
    DWORD pid=0;GetWindowThreadProcessId(hwnd,&pid);
    if(!IsWindow(hwnd)||pid!=GetCurrentProcessId()||!(GetWindowLongPtrW(hwnd,GWL_STYLE)&WS_CHILD)||
        (GetWindowLongPtrW(hwnd,GWL_EXSTYLE)&WS_EX_LAYERED)||
        (GetWindowLongPtrW(GetAncestor(hwnd,GA_ROOT),GWL_EXSTYLE)&WS_EX_LAYERED)||width<16||height<16||width>4096||height>4096)return nullptr;
    try{return new OpticalPresenter(hwnd,static_cast<UINT>(width),static_cast<UINT>(height),false,false,optimized!=0);}
    catch(...){return nullptr;}
}
extern "C" __declspec(dllexport) int __cdecl LGProbeRender(void* ptr,float seconds){
    if(!ptr)return -1;
    HRESULT hr;
    try { hr=static_cast<OpticalPresenter*>(ptr)->render(seconds,0,DXGI_PRESENT_DO_NOT_WAIT); }
    catch(...) { return -1; }
    if(hr==DXGI_ERROR_WAS_STILL_DRAWING||hr==DXGI_STATUS_OCCLUDED)return 1;
    return FAILED(hr)?-1:0;
}
extern "C" __declspec(dllexport) void __cdecl LGProbeDestroy(void* ptr){delete static_cast<OpticalPresenter*>(ptr);}
#else
int main(int argc, char** argv) {
    HWND hwnd = nullptr; HANDLE latency = nullptr;
    bool requestWaitable = false, compact = false, timed = false, copy = false, optimized = false;
    for (int i=1;i<argc;++i) {
        if (std::strcmp(argv[i],"--waitable")==0) requestWaitable=true;
        else if (std::strcmp(argv[i],"--compact")==0) compact=true;
        else if (std::strcmp(argv[i],"--benchmark")==0) timed=true;
        else if (std::strcmp(argv[i],"--copy")==0) copy=true;
        else if (std::strcmp(argv[i],"--optimized")==0) optimized=true;
        else { fprintf(stderr,"Usage: DirectCompositionProbe [--waitable] [--compact] [--benchmark] [--copy] [--optimized]\n"); return 2; }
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
        OpticalPresenter presenter(hwnd,width,height,requestWaitable,copy,optimized);
        latency=presenter.latency;
        printf("Full optics; %s; %s; %s; synthetic moving input. Present calls are not measured scanout.\n",
            optimized?"optimized":"original",copy?"private target + copy":"direct back buffer",latency?"waitable":"regular");
        ShowWindow(hwnd,SW_SHOW);
        using clock=std::chrono::steady_clock; auto start=clock::now(), sample=start; unsigned frames=0;
        MSG msg{}; bool running=true; std::vector<double> intervals; intervals.reserve(256); auto lastPresent=clock::time_point{}; std::vector<double> measured; measured.reserve(1400); unsigned measuredFrames=0; bool completed=false; auto measuredAt=clock::time_point{};
        while(running) {
            while(PeekMessageW(&msg,nullptr,0,0,PM_REMOVE)) { if(msg.message==WM_QUIT){running=false;break;} TranslateMessage(&msg);DispatchMessageW(&msg); }
            if(!running)break;
            if(IsIconic(hwnd)){if(timed)throw std::runtime_error("Benchmark interrupted by minimize");Sleep(50);lastPresent={};continue;}
            if(latency){DWORD wait=MsgWaitForMultipleObjectsEx(1,&latency,100,QS_ALLINPUT,MWMO_INPUTAVAILABLE);if(wait==WAIT_OBJECT_0+1||wait==WAIT_TIMEOUT)continue;if(wait!=WAIT_OBJECT_0)throw std::runtime_error("Frame latency wait failed");}
            HRESULT hr=presenter.render(std::chrono::duration<float>(clock::now()-start).count(),1,0);check(hr); if(hr==DXGI_STATUS_OCCLUDED){if(timed)throw std::runtime_error("Benchmark interrupted by occlusion");Sleep(50);continue;}
            auto now=clock::now();
            if(timed && std::chrono::duration<double>(now-start).count()>=5) {
                if(measuredAt==clock::time_point{}) measuredAt=now;
                else {
                    if(lastPresent!=clock::time_point{}) measured.push_back(std::chrono::duration<double,std::milli>(now-lastPresent).count());
                    ++measuredFrames;
                    double duration=std::chrono::duration<double>(now-measuredAt).count();
                    if(duration>=20) {
                        std::sort(measured.begin(),measured.end());
                        auto percentile=[&](size_t p){return measured.empty()?0.0:measured[(measured.size()*p+99)/100-1];};
                        auto longCount=std::count_if(measured.begin(),measured.end(),[](double x){return x>1000.0/30;});
                        printf("BENCHMARK %ux%u %s: %.1f Present/s; p95 %.2fms; p99 %.2fms; >33ms %lld/%zu\n",width,height,latency?"waitable":"regular",measuredFrames/duration,percentile(95),percentile(99),static_cast<long long>(longCount),measured.size());
                        completed=true;break;
                    }
                }
            }
            if(lastPresent!=clock::time_point{}) intervals.push_back(std::chrono::duration<double,std::milli>(now-lastPresent).count());lastPresent=now;
            ++frames; double seconds=std::chrono::duration<double>(now-sample).count();
            if(seconds>=1){std::sort(intervals.begin(),intervals.end());double p95=intervals.empty()?0:intervals[(intervals.size()*95+99)/100-1];wchar_t title[160];swprintf_s(title,L"DComp | %.1f Present/s | p95 %.1f ms | %ls | 720 px/s",frames/seconds,p95,latency?L"waitable":L"regular");SetWindowTextW(hwnd,title);printf("Present/s %.1f, p95 %.2f ms\n",frames/seconds,p95);frames=0;sample=now;intervals.clear();}
        }
        // All rendering stops before releasing the composition target.
        if(hwnd&&IsWindow(hwnd))DestroyWindow(hwnd);return timed&&!completed?1:0;
    } catch(const std::exception& e){fprintf(stderr,"Probe failed: %s\n",e.what());if(hwnd&&IsWindow(hwnd))DestroyWindow(hwnd);return 1;}
}

#endif
