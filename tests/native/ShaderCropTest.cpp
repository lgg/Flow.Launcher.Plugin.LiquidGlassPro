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
#include <filesystem>
#include <fstream>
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
static void emit(const std::filesystem::path& dir,const char* name,ID3DBlob* code){
    std::filesystem::create_directories(dir);
    std::ofstream out(dir/name,std::ios::binary|std::ios::trunc);
    out.write(static_cast<const char*>(code->GetBufferPointer()),static_cast<std::streamsize>(code->GetBufferSize()));
    if(!out)throw std::runtime_error("Shader bytecode write failed");
}
int main(int argc,char** argv){try{
    if(argc!=1 && (argc!=3 || strcmp(argv[1],"--emit-bytecode")!=0))throw std::runtime_error("Usage: ShaderCropTest [--emit-bytecode directory]");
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
    // Representative physical window sizes at 100%, 125%, 150% and 200% DPI.
    struct Case { unsigned w,h; float dpi,corner,bezel,disp,alpha; bool light; };
    const Case cases[]={{712,131,1,18,12,6.16f,.4f,false},{712,479,1,20,24,0,.54f,true},
        {890,164,1.25f,22,28,7.92f,.26f,false},{1068,719,1.5f,22,30,11.88f,.32f,false},
        {1424,262,2,20,24,5.28f,.54f,true},{712,131,1,0,6,0,.04f,false}};
    for(const auto& item:cases){
        const unsigned pad=static_cast<unsigned>(std::ceil(40*item.dpi)),cw=item.w+2*pad,ch=item.h+2*pad;
        std::vector<unsigned char> data(static_cast<size_t>(cw)*ch*4);
        for(unsigned y=0;y<ch;++y)for(unsigned x=0;x<cw;++x){
            const auto i=(static_cast<size_t>(y)*cw+x)*4;
            data[i]=static_cast<unsigned char>((x*3+y*7)%256);
            data[i+1]=static_cast<unsigned char>(((x/9+y/11)%2)*255);
            data[i+2]=static_cast<unsigned char>((x*11+y*5)%256);data[i+3]=255;
        }
        auto input=makeTarget(d.Get(),cw,ch,data.data()),out=makeTarget(d.Get(),item.w,item.h);
        GlassCB g{};g.size[0]=static_cast<float>(item.w);g.size[1]=static_cast<float>(item.h);
        g.padding[0]=g.padding[1]=static_cast<float>(pad);g.capture[0]=static_cast<float>(cw);g.capture[1]=static_cast<float>(ch);
        g.corner=item.corner*item.dpi;g.bezel=item.bezel*item.dpi;g.slab=7*item.dpi;g.index=1.5168f;g.disp=item.disp;
        g.saturation=1.3f;g.slope=item.light?.78f:.58f;g.intercept=item.light?.12f:.1333f;g.rim=1.19f;
        g.scrim[0]=g.scrim[1]=item.light?.97f:.1333f;g.scrim[2]=item.light?.98f:.149f;g.scrim[3]=item.alpha;
        g.sweep=.5f;g.intensity=.24f;g.width=.22f;g.gloss=.16f;g.map[2]=g.map[3]=1;g.half[0]=.5f/cw;g.half[1]=.5f/ch;
        draw(c.Get(),out,input.srv.Get(),glass.Get(),glassCB.Get(),&g);auto reference=readback(d.Get(),c.Get(),out);
        draw(c.Get(),out,input.srv.Get(),optimizedGlass.Get(),glassCB.Get(),&g);auto optimized=readback(d.Get(),c.Get(),out);
        char label[100];sprintf_s(label,"Optics %ux%u DPI %.2f light=%d",item.w,item.h,item.dpi,item.light?1:0);
        compare(reference,optimized,label);
    }
    if(argc==3){
        std::filesystem::path dir(argv[2]);
        emit(dir,"FullscreenVS.vs_5_0.cso",vsc.Get());emit(dir,"SeparableBlurPS.ps_5_0.cso",bc.Get());
        emit(dir,"LiquidGlassPS.ps_5_0.cso",gc.Get());emit(dir,"LiquidGlassOptimizedPS.ps_5_0.cso",ogc.Get());
    }
    puts("WARP shader crop and optics equivalence passed");return 0;
}catch(const std::exception&e){fprintf(stderr,"FAIL: %s\n",e.what());return 1;}}
