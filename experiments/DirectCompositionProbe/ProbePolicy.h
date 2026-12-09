#pragma once
#include <algorithm>
#include <cmath>
#include <cstddef>
#include <vector>
namespace probe {
constexpr size_t MaxSamples=8192;
inline bool validSize(unsigned w,unsigned h){return w>=16&&h>=16&&w<=4096&&h<=4096&&static_cast<unsigned long long>(w)*h<=16000000;}
inline bool recover(bool benchmark,unsigned attempts){return !benchmark&&attempts<3;}
inline double percentile(std::vector<double> values,unsigned p){
    if(values.empty()||p<1||p>100)return 0;
    std::sort(values.begin(),values.end());return values[(values.size()*p+99)/100-1];
}
inline bool append(std::vector<double>& values,double sample){
    if(values.size()>=MaxSamples||!std::isfinite(sample)||sample<0)return false;
    values.push_back(sample);return true;
}
inline int availableSlot(unsigned mask,bool lost){
    if(lost)return -2;
    for(int i=0;i<3;i++)if(mask&(1u<<i))return i;
    return -1;
}
}
