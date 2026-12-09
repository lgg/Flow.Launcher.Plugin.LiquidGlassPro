#pragma once
// Shared optical renderer owns all D3D calls on one thread. This optional
// backend is loaded at runtime so the executable also starts on Windows 10.
struct ScopedHandle {
    HANDLE value=nullptr;
    ~ScopedHandle(){if(value&&value!=INVALID_HANDLE_VALUE)CloseHandle(value);}
    ScopedHandle()=default;
    ScopedHandle(const ScopedHandle&)=delete;
    ScopedHandle& operator=(const ScopedHandle&)=delete;
};
struct CompositionSwapchainBackend {
    struct Slot { Target target; ComPtr<IPresentationBuffer> buffer; ScopedHandle available; };
    static constexpr int SlotCount=3;
    std::array<Slot,SlotCount> slots;
    ScopedHandle compositionHandle,lost,statisticsEvent;
    ComPtr<IPresentationManager> manager;
    ComPtr<IPresentationSurface> surface;
    ComPtr<IUnknown> visualContent;
    bool independentFlipCapable=false, statisticsEnabled=false;
    UINT64 firstMeasured=0, lastMeasured=0;
    unsigned queued=0, skipped=0, canceled=0, composed=0, independent=0;
    std::vector<UINT64> composedIds, independentIds;
    bool statisticsTruncated=false;
    CompositionSwapchainBackend(ID3D11Device* device,IDCompositionDevice* comp,IDCompositionVisual* visual,UINT w,UINT h){
        HMODULE module=GetModuleHandleW(L"dcomp.dll");
        using FactoryFn=HRESULT(WINAPI*)(IUnknown*,REFIID,void**);
        auto factoryFn=module?reinterpret_cast<FactoryFn>(GetProcAddress(module,"CreatePresentationFactory")):nullptr;
        if(!factoryFn)throw std::runtime_error("Composition Swapchain API unsupported: CreatePresentationFactory export unavailable (Windows 11 required)");
        ComPtr<IPresentationFactory> factory;
        check(factoryFn(device,IID_PPV_ARGS(&factory)));
        if(!factory->IsPresentationSupported())throw std::runtime_error("Composition Swapchain API unsupported by current adapter/driver");
        independentFlipCapable=factory->IsPresentationSupportedWithIndependentFlip()!=FALSE;
        check(factory->CreatePresentationManager(&manager));
        check(manager->GetLostEvent(&lost.value));
        check(DCompositionCreateSurfaceHandle(COMPOSITIONOBJECT_ALL_ACCESS,nullptr,&compositionHandle.value));
        check(manager->CreatePresentationSurface(compositionHandle.value,&surface));
        check(surface->SetAlphaMode(DXGI_ALPHA_MODE_PREMULTIPLIED));
        check(surface->SetColorSpace(DXGI_COLOR_SPACE_RGB_FULL_G22_NONE_P709));
        check(comp->CreateSurfaceFromHandle(compositionHandle.value,&visualContent));
        // Use ordinary compositable shared textures. Do not claim MPO/iFlip:
        // SHARED_DISPLAYABLE is deliberately not requested in this comparison.
        for(auto& slot:slots){
            slot.target=makeTarget(device,w,h,D3D11_RESOURCE_MISC_SHARED|D3D11_RESOURCE_MISC_SHARED_NTHANDLE);
            // Released Windows SDK exposes AddBufferFromResource, not the pre-release shared-handle method.
            check(manager->AddBufferFromResource(slot.target.texture.Get(),&slot.buffer));
            check(slot.buffer->GetAvailableEvent(&slot.available.value));
        }
        check(visual->SetContent(visualContent.Get()));
        bool status=SUCCEEDED(manager->EnablePresentStatisticsKind(PresentStatisticsKind_PresentStatus,true));
        bool compStats=SUCCEEDED(manager->EnablePresentStatisticsKind(PresentStatisticsKind_CompositionFrame,true));
        bool independentStats=SUCCEEDED(manager->EnablePresentStatisticsKind(PresentStatisticsKind_IndependentFlipFrame,true));
        statisticsEnabled=(status||compStats||independentStats)&&SUCCEEDED(manager->GetPresentStatisticsAvailableEvent(&statisticsEvent.value));
        printf("Composition Swapchain supported; independent-flip capability=%d (not requested); buffers=%d; statistics=%d\n",
            independentFlipCapable?1:0,SlotCount,statisticsEnabled?1:0);
    }
    HRESULT acquire(int& slot){
        drainStatistics();
        HANDLE events[SlotCount+1]={lost.value,slots[0].available.value,slots[1].available.value,slots[2].available.value};
        DWORD result=WaitForMultipleObjects(SlotCount+1,events,FALSE,0);
        if(result==WAIT_OBJECT_0)return DXGI_ERROR_DEVICE_REMOVED;
        if(result==WAIT_TIMEOUT)return DXGI_ERROR_WAS_STILL_DRAWING;
        if(result<WAIT_OBJECT_0+1||result>=WAIT_OBJECT_0+SlotCount+1)return E_FAIL;
        slot=probe::availableSlot(1u<<(result-WAIT_OBJECT_0-1),false);
        if(slot<0)return E_FAIL;
        boolean available=0;
        HRESULT checked=slots[slot].buffer->IsAvailable(&available);
        if(FAILED(checked))return checked;
        if(!available)return DXGI_ERROR_WAS_STILL_DRAWING;
        return S_OK;
    }
    HRESULT present(int index,UINT64& presentId){
        if(index<0||index>=SlotCount)return E_INVALIDARG;
        HRESULT hr=surface->SetBuffer(slots[index].buffer.Get());if(FAILED(hr))return hr;
        // Untimed presents use the documented default target time of zero (as early as possible).
        // The shared probe loop already enforces the requested submission cadence.
        UINT64 id=manager->GetNextPresentId();
        hr=manager->Present();
        if(SUCCEEDED(hr)){presentId=id;if(firstMeasured)lastMeasured=id;}
        return hr;
    }
    void beginMeasurement(){firstMeasured=manager->GetNextPresentId();lastMeasured=0;queued=skipped=canceled=composed=independent=0;composedIds.clear();independentIds.clear();statisticsTruncated=false;}
    void countUnique(std::vector<UINT64>& ids,UINT64 id,unsigned& count){
        if(std::find(ids.begin(),ids.end(),id)!=ids.end())return;
        if(ids.size()>=8192){statisticsTruncated=true;return;}
        ids.push_back(id);++count;
    }
    void drainStatistics(){
        if(!statisticsEnabled)return;
        for(int i=0;i<64&&WaitForSingleObject(statisticsEvent.value,0)==WAIT_OBJECT_0;++i){
            ComPtr<IPresentStatistics> stat;
            if(FAILED(manager->GetNextPresentStatistics(&stat))||!stat)break;
            UINT64 id=stat->GetPresentId();
            if(!firstMeasured||id<firstMeasured||id>lastMeasured)continue;
            switch(stat->GetKind()){
                case PresentStatisticsKind_PresentStatus:{
                    ComPtr<IPresentStatusPresentStatistics> status;
                    if(SUCCEEDED(stat.As(&status))){
                        switch(status->GetPresentStatus()){
                            case PresentStatus_Queued:++queued;break;
                            case PresentStatus_Skipped:++skipped;break;
                            case PresentStatus_Canceled:++canceled;break;
                            default:break;
                        }
                    }
                    break;
                }
                case PresentStatisticsKind_CompositionFrame:countUnique(composedIds,id,composed);break;
                case PresentStatisticsKind_IndependentFlipFrame:countUnique(independentIds,id,independent);break;
                default:break;
            }
        }
    }
    ~CompositionSwapchainBackend(){
        // Manager and buffers retain their references until DWM retires them.
        // Never reuse a busy texture or wait indefinitely during teardown.
        if(manager)manager->CancelPresentsFrom(1);
        visualContent.Reset();surface.Reset();
        for(auto& slot:slots)slot.buffer.Reset();
        manager.Reset();
    }
};
