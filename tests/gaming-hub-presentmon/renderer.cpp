// Isolated hosted CI stimulus only. Not shipped. No input, network, injection or game.
#include <windows.h>
#include <d3d11.h>
#include <wrl/client.h>
#include <cstdio>
#ifdef NX_GH_PROFILE_QA
#include "../gaming-hub-profile-v10/own_calls.h"
#endif
using Microsoft::WRL::ComPtr;
static LRESULT CALLBACK Proc(HWND hwnd,UINT m,WPARAM w,LPARAM l) {
#ifdef NX_GH_PROFILE_QA
    // QA-owned one-way end-of-loop signal: leave the HWND in foreground until process teardown;
    // the local direct-call writer flushes on return from wWinMain. No game or arbitrary window.
    if(m==WM_APP+286){PostQuitMessage(0);return 0;}
#endif
    if(m==WM_DESTROY){PostQuitMessage(0);return 0;}
    return DefWindowProcW(hwnd,m,w,l);
}
int WINAPI wWinMain(HINSTANCE h,HINSTANCE,PWSTR args,int){
    WNDCLASSW c{};c.lpfnWndProc=Proc;c.hInstance=h;c.lpszClassName=L"NexoraHostedPresentQA";
    if(!RegisterClassW(&c))return 1;
    HWND hwnd=CreateWindowExW(0,c.lpszClassName,L"NEXORA synthetic DXGI test",WS_OVERLAPPEDWINDOW,
        CW_USEDEFAULT,CW_USEDEFAULT,480,320,nullptr,nullptr,h,nullptr);
    if(!hwnd)return 2;
    ShowWindow(hwnd,SW_SHOWNORMAL);UpdateWindow(hwnd);SetForegroundWindow(hwnd);
#ifdef NX_GH_PROFILE_QA
    if(lstrcmpW(args,L"--focus-only")==0){
        auto end=GetTickCount64()+18000;
        while(GetTickCount64()<end){MSG m;while(PeekMessageW(&m,nullptr,0,0,PM_REMOVE)){
            if(m.message==WM_QUIT)return 0;TranslateMessage(&m);DispatchMessageW(&m);}Sleep(20);}
        return 0;
    }
#else
    (void)args;
#endif
    DXGI_SWAP_CHAIN_DESC sd{};sd.BufferCount=2;sd.BufferDesc.Width=400;sd.BufferDesc.Height=240;
    sd.BufferDesc.Format=DXGI_FORMAT_R8G8B8A8_UNORM;sd.SampleDesc.Count=1;sd.BufferUsage=DXGI_USAGE_RENDER_TARGET_OUTPUT;
    sd.OutputWindow=hwnd;sd.Windowed=TRUE;sd.SwapEffect=DXGI_SWAP_EFFECT_DISCARD;
    ComPtr<ID3D11Device>d;ComPtr<ID3D11DeviceContext>ctx;ComPtr<IDXGISwapChain>swap;
    if(FAILED(D3D11CreateDeviceAndSwapChain(nullptr,D3D_DRIVER_TYPE_WARP,nullptr,0,nullptr,0,D3D11_SDK_VERSION,
        &sd,&swap,&d,nullptr,&ctx)))return 3;
    ComPtr<ID3D11Texture2D>back;ComPtr<ID3D11RenderTargetView>rt;
    if(FAILED(swap->GetBuffer(0,IID_PPV_ARGS(&back)))||FAILED(d->CreateRenderTargetView(back.Get(),nullptr,&rt)))return 4;
#ifdef NX_GH_PROFILE_QA
    OwnCallProbe source;DWORD64 until=GetTickCount64()+655000;
#else
    DWORD64 until=GetTickCount64()+65000;
#endif
    UINT tick=0;
    while(GetTickCount64()<until){
        MSG m;while(PeekMessageW(&m,nullptr,0,0,PM_REMOVE)){if(m.message==WM_QUIT)return 0;TranslateMessage(&m);DispatchMessageW(&m);}
        float rgba[]={0.04f,float((++tick)%120)/600.f,0.28f,1};ctx->ClearRenderTargetView(rt.Get(),rgba);
#ifdef NX_GH_PROFILE_QA
        LARGE_INTEGER before{},after{};QueryPerformanceCounter(&before);
        auto hr=swap->Present(0,0);QueryPerformanceCounter(&after);
        if(!source.add(before.QuadPart,after.QuadPart,hr,GetForegroundWindow()==hwnd))return 6;
        if(FAILED(hr))return 5;
#else
        if(FAILED(swap->Present(0,0)))return 5;
#endif
        Sleep(16);
    }
    return 0;
}
