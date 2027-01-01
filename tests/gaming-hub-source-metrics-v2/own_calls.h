// Only defines instrumentation inside our synthetic source. No game/driver input.
#include <vector>
#include <cstdio>
struct OwnCallProbe {
    struct Row{LONGLONG before,after;HRESULT code;bool foreground;};
    std::vector<Row> rows;
    OwnCallProbe(){rows.reserve(4500);}
    bool add(LONGLONG a,LONGLONG b,HRESULT hr,bool fg){
        if(rows.size()>=65536 || a<=0 || b<a)return false;
        rows.push_back(Row{a,b,hr,fg});return true;
    }
    ~OwnCallProbe(){
        FILE* f=nullptr;
        if(_wfopen_s(&f,L"calls.csv",L"wx")!=0||!f)return;
        LARGE_INTEGER hz{};QueryPerformanceFrequency(&hz);
        fprintf(f,"qpc_frequency,%lld\nbefore,after,hr,foreground\n",hz.QuadPart);
        for(const auto& r:rows)fprintf(f,"%lld,%lld,%ld,%d\n",r.before,r.after,static_cast<long>(r.code),r.foreground?1:0);
        fclose(f);
    }
};
