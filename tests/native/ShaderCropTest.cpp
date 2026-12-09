#define NOMINMAX
#include <windows.h>
#include <d3d11.h>
#include <d3dcompiler.h>
#include <wrl/client.h>
#include <vector>
#include <algorithm>
#include <cstdio>
#include <cstring>
#include <cstdlib>
#include <stdexcept>
#include <cmath>
using Microsoft::WRL::ComPtr;
static void check(HRESULT hr){if(FAILED(hr)){char s[64];sprintf_s(s,"HRESULT 0x%08lX",static_cast<unsigned long>(hr));throw std::runtime_error(s);}}
static ComPtr<ID3DBlob> compile(const char* entry,const char* profile,bool legacy=false){
    ComPtr<ID3DBlob> code,err;const D3D_SHADER_MACRO macros[]={{"LG_LEGACY_SAMPLING_TEST","1"},{nullptr,nullptr}};HRESULT hr=D3DCompileFromFile(L"Shaders/LiquidGlassGpu.hlsl",legacy?macros:nullptr,D3D_COMPILE_STANDARD_FILE_INCLUDE,entry,profile,D3DCOMPILE_OPTIMIZATION_LEVEL3,0,&code,&err);
    if(FAILED(hr)&&err)fprintf(stderr,"%s\n",static_cast<const char*>(err->GetBufferPointer()));check(hr);return code;
}
struct alignas(16) BlurCB {float texel[2],dir[2],radius,pad[3],map[4],half[2],pad2[2];};
struct alignas(16) GlassCB {float size[2],padding[2],capture[2],corner,bezel,slab,index,disp,saturation,slope,intercept,rim,dim,scrim[4],sweep,intensity,width,gloss,map[4],half[2],pad[2];};
static_assert(sizeof(BlurCB)==64);static_assert(sizeof(GlassCB)==128);
struct Target {ComPtr<ID3D11Texture2D> tex;ComPtr<ID3D11ShaderResourceView> srv;ComPtr<ID3D11RenderTargetView> rtv;unsigned w,h;};
static Target makeTarget(ID3D11Device* d,unsigned w,unsigned h,const void* initial=nullptr){
    Target t{};t.w=w;t.h=h;D3D11_TEXTURE2D_DESC x{};x.Width=w;x.Height=h;x.MipLevels=1;x.ArraySize=1;x.Format=DXGI_FORMAT_B8G8R8A8_UNORM;x.SampleDesc.Count=1;x.Usage=D3D11_USAGE_DEFAULT;x.BindFlags=D3D11_BIND_SHADER_RESOURCE|D3D11_BIND_RENDER_TARGET;
    D3D11_SUBRESOURCE_DATA data{initial,w*4,0};check(d->CreateTexture2D(&x,initial?&data:nullptr,&t.tex));check(d->CreateShaderResourceView(t.tex.Get(),nullptr,&t.srv));check(d->CreateRenderTargetView(t.tex.Get(),nullptr,&t.rtv));return t;
}
static ComPtr<ID3D11Buffer> makeBuffer(ID3D11Device*d,unsigned n){D3D11_BUFFER_DESC x{};x.ByteWidth=n;x.Usage=D3D11_USAGE_DEFAULT;x.BindFlags=D3D11_BIND_CONSTANT_BUFFER;ComPtr<ID3D11Buffer>b;check(d->CreateBuffer(&x,nullptr,&b));return b;}
static void draw(ID3D11DeviceContext*c,Target&target,ID3D11ShaderResourceView* input,ID3D11PixelShader*ps,ID3D11Buffer*cb,const void*data){
    c->UpdateSubresource(cb,0,nullptr,data,0,0);D3D11_VIEWPORT vp{0,0,(float)target.w,(float)target.h,0,1};c->RSSetViewports(1,&vp);c->OMSetRenderTargets(1,target.rtv.GetAddressOf(),nullptr);c->PSSetShader(ps,nullptr,0);c->PSSetConstantBuffers(0,1,&cb);c->PSSetShaderResources(0,1,&input);c->Draw(3,0);ID3D11ShaderResourceView*none=nullptr;c->PSSetShaderResources(0,1,&none);c->OMSetRenderTargets(0,nullptr,nullptr);
}
static std::vector<unsigned char> readback(ID3D11Device*d,ID3D11DeviceContext*c,Target&t){
    D3D11_TEXTURE2D_DESC x;t.tex->GetDesc(&x);x.Usage=D3D11_USAGE_STAGING;x.BindFlags=0;x.CPUAccessFlags=D3D11_CPU_ACCESS_READ;ComPtr<ID3D11Texture2D>s;check(d->CreateTexture2D(&x,nullptr,&s));c->CopyResource(s.Get(),t.tex.Get());D3D11_MAPPED_SUBRESOURCE map{};check(c->Map(s.Get(),0,D3D11_MAP_READ,0,&map));std::vector<unsigned char>out(t.w*t.h*4);for(unsigned y=0;y<t.h;y++)memcpy(out.data()+y*t.w*4,(unsigned char*)map.pData+y*map.RowPitch,t.w*4);c->Unmap(s.Get(),0);return out;
}
static void compare(const std::vector<unsigned char>&a,const std::vector<unsigned char>&b,const char*name){
    int maxDiff=0;size_t bad=0;for(size_t i=0;i<a.size();i++){int diff=std::abs((int)a[i]-(int)b[i]);maxDiff=std::max(maxDiff,diff);if(diff>3)bad++;}printf("%s: max channel delta=%d; >3=%zu\n",name,maxDiff,bad);if(bad)throw std::runtime_error("Direct crop changed rendered pixels");
}
int main(){try{
    ComPtr<ID3D11Device>d;ComPtr<ID3D11DeviceContext>c;check(D3D11CreateDevice(nullptr,D3D_DRIVER_TYPE_WARP,nullptr,D3D11_CREATE_DEVICE_BGRA_SUPPORT,nullptr,0,D3D11_SDK_VERSION,&d,nullptr,&c));
    auto vsc=compile("FullscreenVS","vs_5_0"),bc=compile("SeparableBlurPS","ps_5_0"),gc=compile("LiquidGlassPS","ps_5_0");
    ComPtr<ID3D11VertexShader>vs;ComPtr<ID3D11PixelShader>blur,glass,legacyBlur,legacyGlass,optimizedGlass;
    auto ogc=compile("LiquidGlassOptimizedPS","ps_5_0");
    check(d->CreatePixelShader(ogc->GetBufferPointer(),ogc->GetBufferSize(),nullptr,&optimizedGlass));
    auto lbc=compile("SeparableBlurPS","ps_5_0",true),lgc=compile("LiquidGlassPS","ps_5_0",true);
    check(d->CreatePixelShader(lbc->GetBufferPointer(),lbc->GetBufferSize(),nullptr,&legacyBlur));check(d->CreatePixelShader(lgc->GetBufferPointer(),lgc->GetBufferSize(),nullptr,&legacyGlass));
    check(d->CreateVertexShader(vsc->GetBufferPointer(),vsc->GetBufferSize(),nullptr,&vs));check(d->CreatePixelShader(bc->GetBufferPointer(),bc->GetBufferSize(),nullptr,&blur));check(d->CreatePixelShader(gc->GetBufferPointer(),gc->GetBufferSize(),nullptr,&glass));
    D3D11_SAMPLER_DESC sd{};sd.Filter=D3D11_FILTER_MIN_MAG_MIP_LINEAR;sd.AddressU=sd.AddressV=sd.AddressW=D3D11_TEXTURE_ADDRESS_CLAMP;sd.MaxAnisotropy=1;sd.MaxLOD=D3D11_FLOAT32_MAX;sd.ComparisonFunc=D3D11_COMPARISON_NEVER;ComPtr<ID3D11SamplerState>sampler;check(d->CreateSamplerState(&sd,&sampler));
    c->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);c->VSSetShader(vs.Get(),nullptr,0);c->PSSetSamplers(0,1,sampler.GetAddressOf());
    constexpr unsigned sw=64,sh=64,w=32,h=24,left=13,top=17;
    std::vector<unsigned char>pixels(sw*sh*4);for(unsigned y=0;y<sh;y++)for(unsigned x=0;x<sw;x++){auto i=(y*sw+x)*4;pixels[i]=(unsigned char)((x*7+y*13)%256);pixels[i+1]=(unsigned char)((x*17+y*3)%256);pixels[i+2]=(unsigned char)((x*5+y*19)%256);pixels[i+3]=255;}
    auto source=makeTarget(d.Get(),sw,sh,pixels.data()),cropped=makeTarget(d.Get(),w,h);D3D11_BOX box{left,top,0,left+w,top+h,1};c->CopySubresourceRegion(cropped.tex.Get(),0,0,0,0,source.tex.Get(),0,&box);
    auto blurCB=makeBuffer(d.Get(),sizeof(BlurCB)),glassCB=makeBuffer(d.Get(),sizeof(GlassCB));
    for(float radius:{0.f,3.5f,12.f}){
        std::vector<unsigned char>out[2];
        for(int direct=0;direct<2;direct++){
            unsigned bw=radius>=8?w/2:w,bh=radius>=8?h/2:h;
            auto horizontal=makeTarget(d.Get(),bw,bh),vertical=makeTarget(d.Get(),bw,bh),result=makeTarget(d.Get(),24,16);
            float map[4]={direct?(float)left/sw:0,direct?(float)top/sh:0,direct?(float)w/sw:1,direct?(float)h/sh:1};
            ID3D11ShaderResourceView* input=direct?source.srv.Get():cropped.srv.Get();
            if(radius>.25f){
                BlurCB hb{};hb.texel[0]=1.f/w;hb.texel[1]=1.f/h;hb.dir[0]=1;hb.radius=radius;std::copy(map,map+4,hb.map);hb.half[0]=.5f/w;hb.half[1]=.5f/h;
                draw(c.Get(),horizontal,input,direct?blur.Get():legacyBlur.Get(),blurCB.Get(),&hb);
                BlurCB vb=hb;vb.dir[0]=0;vb.dir[1]=1;vb.map[0]=vb.map[1]=0;vb.map[2]=vb.map[3]=1;vb.half[0]=.5f/bw;vb.half[1]=.5f/bh;
                draw(c.Get(),vertical,horizontal.srv.Get(),direct?blur.Get():legacyBlur.Get(),blurCB.Get(),&vb);input=vertical.srv.Get();
            }
            GlassCB g{};g.size[0]=24;g.size[1]=16;g.padding[0]=g.padding[1]=4;g.capture[0]=w;g.capture[1]=h;g.corner=5;g.bezel=8;g.slab=7;g.index=1.5168f;g.disp=6.16f;g.saturation=1.3f;g.slope=.58f;g.intercept=.1333f;g.rim=1.19f;g.scrim[0]=g.scrim[1]=.1333f;g.scrim[2]=.149f;g.scrim[3]=.4f;g.sweep=.5f;g.intensity=.24f;g.width=.22f;g.gloss=.16f;
            if(radius>.25f){g.map[2]=g.map[3]=1;g.half[0]=.5f/bw;g.half[1]=.5f/bh;}else{std::copy(map,map+4,g.map);g.half[0]=.5f/w;g.half[1]=.5f/h;}
            draw(c.Get(),result,input,direct?glass.Get():legacyGlass.Get(),glassCB.Get(),&g);out[direct]=readback(d.Get(),c.Get(),result);
            if(direct){
                for(float corner:{0.f,2.f,5.f,12.f})for(float dispersion:{0.f,6.16f,20.f}){
                    g.corner=corner;g.disp=dispersion;
                    draw(c.Get(),result,input,glass.Get(),glassCB.Get(),&g);auto reference=readback(d.Get(),c.Get(),result);
                    draw(c.Get(),result,input,optimizedGlass.Get(),glassCB.Get(),&g);auto optimized=readback(d.Get(),c.Get(),result);
                    compare(reference,optimized,"Original vs optimized optics (BGRA8 channel tolerance 3)");
                }
            }
        }
        char label[64];sprintf_s(label,"blur %.1f direct vs cropped",radius);compare(out[0],out[1],label);
    }
    puts("WARP shader crop equivalence passed");return 0;
}catch(const std::exception&e){fprintf(stderr,"FAIL: %s\n",e.what());return 1;}}
