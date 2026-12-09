#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <d3d11.h>
#include <dxgi1_4.h>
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
#include <cstdlib>
#include <locale>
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
#include "ProbePolicy.h"
#include "GpuTiming.h"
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
    GpuTiming gpuTiming;
    ComPtr<IDXGIAdapter3> memoryAdapter;
    UINT64 localPeak=0, nonLocalPeak=0; bool memoryAvailable=false;
    OpticalPresenter(HWND hwnd,UINT width,UINT height,bool requestWaitable,bool useCopy,bool optimized,bool compositionApi=false):copy(useCopy){
        try {
        
        UINT deviceFlags=D3D11_CREATE_DEVICE_BGRA_SUPPORT;
        if(compositionApi)deviceFlags|=D3D11_CREATE_DEVICE_SINGLETHREADED|D3D11_CREATE_DEVICE_PREVENT_INTERNAL_THREADING_OPTIMIZATIONS;
        check(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, deviceFlags, nullptr, 0, D3D11_SDK_VERSION, &device, nullptr, &ctx));
        ComPtr<IDXGIDevice> dxgi; check(device.As(&dxgi));
        ComPtr<IDXGIAdapter> memoryBase;if(SUCCEEDED(dxgi->GetAdapter(&memoryBase)))memoryBase.As(&memoryAdapter);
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
        gpuTiming.initialize(device.Get());

        } catch(...) { if(latency)CloseHandle(latency);latency=nullptr;throw; }
    }
    HRESULT render(float seconds,UINT sync,UINT flags){
            int slot=-1;
            if(modern){HRESULT acquired=modern->acquire(slot);if(acquired!=S_OK)return acquired;}
            auto& destination=modern?modern->slots[slot].target:back;
            auto started=std::chrono::steady_clock::now();
            int gpuSample=gpuTiming.begin(ctx.Get());
            float time[4]={seconds,0,0,0};
            draw(ctx.Get(),scene,scenePs.Get(),timeBuffer.Get(),time);
            draw(ctx.Get(),horizontal,blurPs.Get(),blurBuffer.Get(),&h,scene.srv.Get());
            draw(ctx.Get(),vertical,blurPs.Get(),blurBuffer.Get(),&v,horizontal.srv.Get());
            draw(ctx.Get(),copy?intermediate:destination,glassPs.Get(),glassBuffer.Get(),&g,vertical.srv.Get());
            if(copy)ctx->CopyResource(destination.texture.Get(),intermediate.texture.Get());
            gpuTiming.end(ctx.Get(),gpuSample);
            auto submitted=std::chrono::steady_clock::now();
            HRESULT hr=modern?modern->present(slot,lastPresentId):chain->Present(sync,flags);
            lastRenderMs=std::chrono::duration<double,std::milli>(submitted-started).count();
            lastPresentMs=std::chrono::duration<double,std::milli>(std::chrono::steady_clock::now()-submitted).count();
            return hr;
    }
    void sampleMemory(){
        if(!memoryAdapter)return;
        DXGI_QUERY_VIDEO_MEMORY_INFO local{},nonLocal{};
        if(SUCCEEDED(memoryAdapter->QueryVideoMemoryInfo(0,DXGI_MEMORY_SEGMENT_GROUP_LOCAL,&local))&&
            SUCCEEDED(memoryAdapter->QueryVideoMemoryInfo(0,DXGI_MEMORY_SEGMENT_GROUP_NON_LOCAL,&nonLocal))){
            memoryAvailable=true;localPeak=(std::max)(localPeak,local.CurrentUsage);nonLocalPeak=(std::max)(nonLocalPeak,nonLocal.CurrentUsage);
        }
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
extern "C" __declspec(dllexport) void* __cdecl LGProbeCreateEx(HWND hwnd, int width,int height,int optimized,int compositionApi){
    DWORD pid=0;GetWindowThreadProcessId(hwnd,&pid);
    if(!IsWindow(hwnd)||pid!=GetCurrentProcessId()||!(GetWindowLongPtrW(hwnd,GWL_STYLE)&WS_CHILD)||
        (GetWindowLongPtrW(hwnd,GWL_EXSTYLE)&WS_EX_LAYERED)||
        (GetWindowLongPtrW(GetAncestor(hwnd,GA_ROOT),GWL_EXSTYLE)&WS_EX_LAYERED)||width<16||height<16||width>4096||height>4096)return nullptr;
    try{return new OpticalPresenter(hwnd,static_cast<UINT>(width),static_cast<UINT>(height),false,false,optimized!=0,compositionApi!=0);}
    catch(...){return nullptr;}
}
extern "C" __declspec(dllexport) void* __cdecl LGProbeCreate(HWND hwnd, int width,int height,int optimized){return LGProbeCreateEx(hwnd,width,height,optimized,0);}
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
static unsigned long long processCpu100ns(){
    FILETIME creation{},exit{},kernel{},user{};
    if(!GetProcessTimes(GetCurrentProcess(),&creation,&exit,&kernel,&user))return 0;
    ULARGE_INTEGER k{},u{};k.LowPart=kernel.dwLowDateTime;k.HighPart=kernel.dwHighDateTime;
    u.LowPart=user.dwLowDateTime;u.HighPart=user.dwHighDateTime;return k.QuadPart+u.QuadPart;
}
static int selfTest(){
    if(!probe::validSize(712,131)||probe::validSize(0,479)||probe::validSize(4096,4096)||
        probe::availableSlot(0,false)!=-1||probe::availableSlot(4,false)!=2||probe::availableSlot(7,true)!=-2||
        !probe::recover(false,2)||probe::recover(false,3)||probe::recover(true,0)||
        probe::percentile({1,3,2,10},95)!=10||probe::percentile({1,3,2,10},50)!=2)return 1;
    std::vector<double> bounded(probe::MaxSamples,1);
    if(probe::append(bounded,2)||probe::append(bounded,-1))return 1;
    puts("PASS: probe policy — bounded samples, size, loss, free buffers and percentiles");return 0;
}
int main(int argc, char** argv) {
    HWND hwnd=nullptr;
    bool requestWaitable=false,compact=false,timed=false,copy=false,optimized=false,compositionApi=false;
    const char* csvPath=nullptr; int fps=60;
    if(argc==2&&std::strcmp(argv[1],"--self-test")==0)return selfTest();
    for(int i=1;i<argc;++i){
        if(std::strcmp(argv[i],"--waitable")==0)requestWaitable=true;
        else if(std::strcmp(argv[i],"--compact")==0)compact=true;
        else if(std::strcmp(argv[i],"--benchmark")==0)timed=true;
        else if(std::strcmp(argv[i],"--copy")==0)copy=true;
        else if(std::strcmp(argv[i],"--optimized")==0)optimized=true;
        else if(std::strcmp(argv[i],"--composition")==0)compositionApi=true;
        else if(std::strcmp(argv[i],"--csv")==0&&i+1<argc)csvPath=argv[++i];
        else if(std::strcmp(argv[i],"--fps")==0&&i+1<argc){
            char* end=nullptr;long n=strtol(argv[++i],&end,10);if(!end||*end||n<15||n>240){fprintf(stderr,"FPS must be 15..240\n");return 2;}fps=static_cast<int>(n);
        }
        else{fprintf(stderr,"Usage: DirectCompositionProbe [--composition | --waitable] [--compact] [--benchmark] [--copy] [--optimized] [--fps 15..240] [--csv file]\n");return 2;}
    }
    if((compositionApi&&requestWaitable)||(csvPath&&!timed)){fprintf(stderr,"Incompatible options. --waitable is DXGI-only; --csv requires --benchmark.\n");return 2;}
    UINT width=712,height=compact?131:479;
    SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    try{
        WNDCLASSW cls{};cls.lpfnWndProc=wndproc;cls.hInstance=GetModuleHandleW(nullptr);cls.lpszClassName=L"LiquidGlassDCompProbe";
        if(!RegisterClassW(&cls))throw std::runtime_error("RegisterClassW");
        constexpr DWORD style=WS_OVERLAPPEDWINDOW;
        RECT rect{0,0,static_cast<LONG>(width),static_cast<LONG>(height)};
        if(!AdjustWindowRectEx(&rect,style,FALSE,WS_EX_NOREDIRECTIONBITMAP))throw std::runtime_error("AdjustWindowRectEx");
        hwnd=CreateWindowExW(WS_EX_NOREDIRECTIONBITMAP,cls.lpszClassName,L"LiquidGlass full-optics probe",style,CW_USEDEFAULT,CW_USEDEFAULT,
            rect.right-rect.left,rect.bottom-rect.top,nullptr,nullptr,cls.hInstance,nullptr);
        if(!hwnd)throw std::runtime_error("CreateWindowExW");
        RECT physical{0,0,static_cast<LONG>(width),static_cast<LONG>(height)};
        if(!AdjustWindowRectExForDpi(&physical,style,FALSE,WS_EX_NOREDIRECTIONBITMAP,GetDpiForWindow(hwnd))||
            !SetWindowPos(hwnd,nullptr,0,0,physical.right-physical.left,physical.bottom-physical.top,SWP_NOMOVE|SWP_NOZORDER|SWP_NOACTIVATE))
            throw std::runtime_error("Physical client sizing failed");
        auto create=[&](){return std::make_unique<OpticalPresenter>(hwnd,width,height,requestWaitable,copy,optimized,compositionApi);};
        auto presenter=create();
        if(timed&&requestWaitable&&!presenter->latency)throw std::runtime_error("Requested waitable swapchain unavailable; comparison rejected");
        const char* backend=compositionApi?"composition-api":presenter->latency?"dxgi-waitable":"dxgi";
        printf("Full optics; backend=%s; optics=%s; copy=%d; fps cap=%d; synthetic moving input. Present calls are not scanout.\n",backend,optimized?"optimized":"original",copy?1:0,fps);
        ShowWindow(hwnd,SW_SHOW);
        const auto initialMonitor=MonitorFromWindow(hwnd,MONITOR_DEFAULTTONEAREST);
        const UINT initialDpi=GetDpiForWindow(hwnd);
        using clock=std::chrono::steady_clock;
        const auto period=std::chrono::duration_cast<clock::duration>(std::chrono::duration<double>(1.0/fps));
        auto start=clock::now(),due=start,reportAt=start,lastPresent=clock::time_point{},measuredAt=clock::time_point{},lastProgress=start;
        LARGE_INTEGER qpcFrequency{};QueryPerformanceFrequency(&qpcFrequency);
        unsigned frames=0,measuredFrames=0,deferrals=0,recoveries=0;
        unsigned long long cpuStart=0;SIZE_T peakWorking=0,peakPrivate=0;
        struct Row{LONGLONG qpc;UINT64 presentId;double interval,render,present;};
        std::vector<Row> rows;rows.reserve(1500);
        std::vector<double> intervals,renderTimes,presentTimes;intervals.reserve(1500);renderTimes.reserve(1500);presentTimes.reserve(1500);
        ScopedHandle deadlineTimer;deadlineTimer.value=CreateWaitableTimerExW(nullptr,nullptr,0x00000002,TIMER_ALL_ACCESS);
        if(!deadlineTimer.value)deadlineTimer.value=CreateWaitableTimerW(nullptr,FALSE,nullptr);
        bool running=true,completed=false;MSG msg{};
        while(running){
            while(PeekMessageW(&msg,nullptr,0,0,PM_REMOVE)){if(msg.message==WM_QUIT){running=false;break;}TranslateMessage(&msg);DispatchMessageW(&msg);}
            if(!running)break;
            if(IsIconic(hwnd)||!IsWindowVisible(hwnd)){
                if(timed)throw std::runtime_error("Benchmark interrupted by hide/minimize");
                MsgWaitForMultipleObjectsEx(0,nullptr,50,QS_ALLINPUT,MWMO_INPUTAVAILABLE);due=clock::now();lastPresent={};continue;
            }
            if(timed&&(MonitorFromWindow(hwnd,MONITOR_DEFAULTTONEAREST)!=initialMonitor||GetDpiForWindow(hwnd)!=initialDpi))
                throw std::runtime_error("Benchmark interrupted by monitor/DPI change");
            RECT client{};if(!GetClientRect(hwnd,&client))throw std::runtime_error("Client size unavailable");
            UINT w=static_cast<UINT>(client.right-client.left),h=static_cast<UINT>(client.bottom-client.top);
            if(w!=width||h!=height){
                if(timed)throw std::runtime_error("Benchmark interrupted by resize/DPI change");
                if(!probe::validSize(w,h)){MsgWaitForMultipleObjectsEx(0,nullptr,50,QS_ALLINPUT,MWMO_INPUTAVAILABLE);continue;}
                presenter.reset();width=w;height=h;presenter=create();due=clock::now();lastPresent={};
            }
            auto before=clock::now();
            if(timed&&(before-lastProgress>std::chrono::seconds(3)||before-start>std::chrono::seconds(35)))
                throw std::runtime_error("Benchmark stopped: presentation stalled or timed out");
            if(before<due){
                auto ticks=std::chrono::duration_cast<std::chrono::duration<LONGLONG,std::ratio<1,10000000>>>(due-before).count();
                LARGE_INTEGER relative{};relative.QuadPart=-std::max<LONGLONG>(1,ticks);
                if(deadlineTimer.value&&SetWaitableTimer(deadlineTimer.value,&relative,0,nullptr,nullptr,FALSE))
                    MsgWaitForMultipleObjectsEx(1,&deadlineTimer.value,100,QS_ALLINPUT,MWMO_INPUTAVAILABLE);
                else MsgWaitForMultipleObjectsEx(0,nullptr,1,QS_ALLINPUT,MWMO_INPUTAVAILABLE);
                continue;
            }
            due+=period;if(due<before)due=before+period;
            if(presenter->latency){
                HANDLE event=presenter->latency;DWORD wait=MsgWaitForMultipleObjectsEx(1,&event,100,QS_ALLINPUT,MWMO_INPUTAVAILABLE);
                if(wait==WAIT_OBJECT_0+1||wait==WAIT_TIMEOUT){if(measuredAt!=clock::time_point{})++deferrals;continue;}
                if(wait!=WAIT_OBJECT_0)throw std::runtime_error("Frame latency wait failed");
            }
            if(timed&&measuredAt==clock::time_point{}&&std::chrono::duration<double>(before-start).count()>=5){
                measuredAt=before;cpuStart=processCpu100ns();lastPresent={};
                presenter->gpuTiming.startMeasurement();presenter->sampleMemory();
                if(presenter->modern)presenter->modern->beginMeasurement();
            }
            HRESULT hr=presenter->render(std::chrono::duration<float>(before-start).count(),1,0);
            if(hr==DXGI_ERROR_WAS_STILL_DRAWING){if(measuredAt!=clock::time_point{})++deferrals;continue;}
            if(hr==DXGI_STATUS_OCCLUDED){if(timed)throw std::runtime_error("Benchmark interrupted by occlusion");lastPresent={};continue;}
            if(FAILED(hr)){
                if(!probe::recover(timed,recoveries))check(hr);
                fprintf(stderr,"Presenter lost (0x%08lX); recreating (%u/3)\n",static_cast<unsigned long>(hr),++recoveries);
                presenter.reset();Sleep(100);presenter=create();due=clock::now();lastPresent={};continue;
            }
            auto now=clock::now();lastProgress=now;++frames;
            if(measuredAt!=clock::time_point{}){
                double interval=lastPresent==clock::time_point{}?0:std::chrono::duration<double,std::milli>(now-lastPresent).count();
                if(rows.size()>=probe::MaxSamples||(!intervals.empty()&&interval<=0))throw std::runtime_error("Invalid/bounded benchmark sample");
                if(interval>0&&!probe::append(intervals,interval))throw std::runtime_error("Interval sample budget exceeded");
                if(!probe::append(renderTimes,presenter->lastRenderMs)||!probe::append(presentTimes,presenter->lastPresentMs))throw std::runtime_error("Timing sample invalid");
                LARGE_INTEGER qpc{};QueryPerformanceCounter(&qpc);
                rows.push_back({qpc.QuadPart,presenter->lastPresentId,interval,presenter->lastRenderMs,presenter->lastPresentMs});++measuredFrames;
                double duration=std::chrono::duration<double>(now-measuredAt).count();
                if(duration>=20){
                    presenter->sampleMemory();
                    auto cpuEnd=processCpu100ns();
                    PROCESS_MEMORY_COUNTERS_EX memory{};memory.cb=sizeof(memory);
                    if(GetProcessMemoryInfo(GetCurrentProcess(),reinterpret_cast<PROCESS_MEMORY_COUNTERS*>(&memory),sizeof(memory))){
                        peakWorking=(std::max)(peakWorking,memory.WorkingSetSize);peakPrivate=(std::max)(peakPrivate,memory.PrivateUsage);
                    }
                    // Drain already-ready GPU/statistics samples without a forced GPU wait.
                    presenter->gpuTiming.poll(presenter->ctx.Get());
                    if(presenter->modern)presenter->modern->drainStatistics();
                    auto* modern=presenter->modern.get();
                    auto longCount=std::count_if(intervals.begin(),intervals.end(),[](double x){return x>1000.0/30;});
                    double cpuMs=cpuEnd>=cpuStart?(cpuEnd-cpuStart)/10000.0:0;
                    printf("BENCHMARK %ux%u %s: %.1f Present/s; p50 %.2fms; p95 %.2fms; p99 %.2fms; >33ms %lld/%zu; deferred=%u\n",
                        width,height,backend,measuredFrames/duration,probe::percentile(intervals,50),probe::percentile(intervals,95),
                        probe::percentile(intervals,99),static_cast<long long>(longCount),intervals.size(),deferrals);
                    printf("CPU render p95 %.3fms; Present-call p95 %.3fms; process CPU %.1fms; sampled peak working/private bytes %llu/%llu\n",
                        probe::percentile(renderTimes,95),probe::percentile(presentTimes,95),cpuMs,
                        static_cast<unsigned long long>(peakWorking),static_cast<unsigned long long>(peakPrivate));
                    if(!presenter->gpuTiming.samples.empty())printf("GPU pass p95 %.3fms; samples=%zu; dropped=%u\n",
                        probe::percentile(presenter->gpuTiming.samples,95),presenter->gpuTiming.samples.size(),presenter->gpuTiming.dropped+presenter->gpuTiming.unfinished());
                    else puts("GPU pass: N/A");
                    if(presenter->memoryAvailable)printf("Process GPU local/nonlocal peak bytes %llu/%llu\n",presenter->localPeak,presenter->nonLocalPeak);
                    else puts("Process GPU memory: N/A");
                    if(modern&&modern->statisticsEnabled)printf("Native status queued/skipped/canceled %u/%u/%u; distinct present IDs used in composition=%u; independent flip=%u; statistics truncated=%d. Not scanout FPS.\n",
                        modern->queued,modern->skipped,modern->canceled,modern->composed,modern->independent,modern->statisticsTruncated?1:0);
                    else puts("Native presentation statistics: N/A");
                    if(modern&&modern->statisticsEnabled&&modern->composed==0&&modern->independent==0)
                        puts("No attributed composition/flip samples: visibility and delivery inconclusive.");
                    if(csvPath){
                        std::ofstream out(csvPath,std::ios::trunc);out.imbue(std::locale::classic());
                        out<<"backend,width,height,fps_cap,optics,copy,qpc_frequency,qpc,present_id,interval_ms,cpu_render_ms,cpu_present_ms\n";
                        for(const auto& row:rows){out<<backend<<','<<width<<','<<height<<','<<fps<<','<<(optimized?"optimized":"original")<<','<<copy<<','<<qpcFrequency.QuadPart<<','<<row.qpc<<',';
                            if(row.presentId)out<<row.presentId;out<<',';if(row.interval>0)out<<row.interval;out<<','<<row.render<<','<<row.present<<'\n';}
                        if(!out)throw std::runtime_error("CSV write failed");
                    }
                    completed=true;break;
                }
            }
            lastPresent=now;
            double elapsed=std::chrono::duration<double>(now-reportAt).count();
            if(elapsed>=1){
                if(measuredAt!=clock::time_point{}){
                    presenter->sampleMemory();PROCESS_MEMORY_COUNTERS_EX memory{};memory.cb=sizeof(memory);
                    if(GetProcessMemoryInfo(GetCurrentProcess(),reinterpret_cast<PROCESS_MEMORY_COUNTERS*>(&memory),sizeof(memory))){
                        peakWorking=(std::max)(peakWorking,memory.WorkingSetSize);peakPrivate=(std::max)(peakPrivate,memory.PrivateUsage);}
                }
                wchar_t title[128];swprintf_s(title,L"Full optics | %.1f Present/s | %ls",frames/elapsed,compositionApi?L"Composition API":L"DXGI");
                SetWindowTextW(hwnd,title);frames=0;reportAt=now;
            }
        }
        presenter.reset();if(hwnd&&IsWindow(hwnd))DestroyWindow(hwnd);return timed&&!completed?1:0;
    }catch(const std::exception& e){fprintf(stderr,"Probe failed: %s\n",e.what());if(hwnd&&IsWindow(hwnd))DestroyWindow(hwnd);return 1;}
}
#endif
