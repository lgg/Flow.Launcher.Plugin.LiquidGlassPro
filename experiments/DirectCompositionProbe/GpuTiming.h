#pragma once
// Nonblocking timestamp queries. A full ring drops timing samples, never frames.
struct GpuTiming {
    struct Slot {ComPtr<ID3D11Query> disjoint,begin,end;bool pending=false,measured=false;};
    std::array<Slot,6> slots;
    bool enabled=false,measuring=false;unsigned dropped=0;
    std::vector<double> samples;
    void initialize(ID3D11Device* device){
        for(auto& slot:slots){
            D3D11_QUERY_DESC q{D3D11_QUERY_TIMESTAMP_DISJOINT,0};
            if(FAILED(device->CreateQuery(&q,&slot.disjoint)))return;
            q.Query=D3D11_QUERY_TIMESTAMP;
            if(FAILED(device->CreateQuery(&q,&slot.begin))||FAILED(device->CreateQuery(&q,&slot.end)))return;
        }
        enabled=true;samples.reserve(1500);
    }
    void poll(ID3D11DeviceContext* ctx){
        if(!enabled)return;
        for(auto& slot:slots){
            if(!slot.pending)continue;
            D3D11_QUERY_DATA_TIMESTAMP_DISJOINT frequency{};UINT64 begin=0,end=0;
            HRESULT a=ctx->GetData(slot.disjoint.Get(),&frequency,sizeof(frequency),D3D11_ASYNC_GETDATA_DONOTFLUSH);
            HRESULT b=ctx->GetData(slot.begin.Get(),&begin,sizeof(begin),D3D11_ASYNC_GETDATA_DONOTFLUSH);
            HRESULT c=ctx->GetData(slot.end.Get(),&end,sizeof(end),D3D11_ASYNC_GETDATA_DONOTFLUSH);
            if(FAILED(a)||FAILED(b)||FAILED(c)){enabled=false;return;}
            if(a!=S_OK||b!=S_OK||c!=S_OK)continue;
            if(slot.measured){
                if(frequency.Disjoint||!frequency.Frequency||end<begin||!probe::append(samples,(end-begin)*1000.0/frequency.Frequency))++dropped;
            }
            slot.pending=false;
        }
    }
    int begin(ID3D11DeviceContext* ctx){
        if(!measuring)return -1;
        poll(ctx);if(!enabled)return -1;
        for(size_t i=0;i<slots.size();++i)if(!slots[i].pending){
            auto& s=slots[i];ctx->Begin(s.disjoint.Get());ctx->End(s.begin.Get());s.measured=measuring;return static_cast<int>(i);
        }
        if(measuring)++dropped;return -1;
    }
    void end(ID3D11DeviceContext* ctx,int index){
        if(index<0)return;auto& slot=slots[index];ctx->End(slot.end.Get());ctx->End(slot.disjoint.Get());slot.pending=true;
    }
    unsigned unfinished() const {unsigned n=0;for(const auto& s:slots)if(s.pending&&s.measured)++n;return n;}
    void startMeasurement(){measuring=true;samples.clear();dropped=0;for(auto& slot:slots)slot.measured=false;}
};
