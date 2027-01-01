// Isolated hosted CI stimulus only. Not shipped. No input, network, injection or game.
#include <windows.h>
#include <d3d11.h>
#include <wrl/client.h>
#include <cstdio>
#include <cwchar>
using Microsoft::WRL::ComPtr;
static LRESULT CALLBACK Proc(HWND hwnd,UINT m,WPARAM w,LPARAM l) {
    if(m==WM_DESTROY){PostQuitMessage(0);return 0;}
    return DefWindowProcW(hwnd,m,w,l);
}
int WINAPI wWinMain(HINSTANCE h,HINSTANCE,PWSTR command,int){
    // Separate test-only arm; manipulates ONLY this window, never injects Alt+Tab or global input.
    bool fullLease=command!=nullptr && std::wcscmp(command,L"--owned-full-lease")==0;
    WNDCLASSW c{};c.lpfnWndProc=Proc;c.hInstance=h;c.lpszClassName=L"NexoraHostedPresentQA";
    if(!RegisterClassW(&c))return 1;
    HWND hwnd=CreateWindowExW(0,c.lpszClassName,L"NEXORA synthetic DXGI test",WS_OVERLAPPEDWINDOW,
        CW_USEDEFAULT,CW_USEDEFAULT,480,320,nullptr,nullptr,h,nullptr);
    if(!hwnd)return 2;
    ShowWindow(hwnd,SW_SHOWNORMAL);UpdateWindow(hwnd);SetForegroundWindow(hwnd);
    DXGI_SWAP_CHAIN_DESC sd{};sd.BufferCount=2;sd.BufferDesc.Width=400;sd.BufferDesc.Height=240;
    sd.BufferDesc.Format=DXGI_FORMAT_R8G8B8A8_UNORM;sd.SampleDesc.Count=1;sd.BufferUsage=DXGI_USAGE_RENDER_TARGET_OUTPUT;
    sd.OutputWindow=hwnd;sd.Windowed=TRUE;sd.SwapEffect=DXGI_SWAP_EFFECT_DISCARD;
    ComPtr<ID3D11Device>d;ComPtr<ID3D11DeviceContext>ctx;ComPtr<IDXGISwapChain>swap;
    if(FAILED(D3D11CreateDeviceAndSwapChain(nullptr,D3D_DRIVER_TYPE_WARP,nullptr,0,nullptr,0,D3D11_SDK_VERSION,
        &sd,&swap,&d,nullptr,&ctx)))return 3;
    ComPtr<ID3D11Texture2D>back;ComPtr<ID3D11RenderTargetView>rt;
    if(FAILED(swap->GetBuffer(0,IID_PPV_ARGS(&back)))||FAILED(d->CreateRenderTargetView(back.Get(),nullptr,&rt)))return 4;
    DWORD64 birth=GetTickCount64(),until=birth+(fullLease?640000:65000);UINT tick=0;
    bool hid=false,restored=false,stalled=false;
    while(GetTickCount64()<until){
        MSG m;while(PeekMessageW(&m,nullptr,0,0,PM_REMOVE)){if(m.message==WM_QUIT)return 0;TranslateMessage(&m);DispatchMessageW(&m);}
        if(fullLease){
            DWORD64 elapsed=GetTickCount64()-birth;
            if(elapsed>=100000 && !hid){ShowWindow(hwnd,SW_MINIMIZE);hid=true;}
            if(elapsed>=116000 && !restored){ShowWindow(hwnd,SW_RESTORE);SetForegroundWindow(hwnd);restored=true;}
            if(elapsed>=200000 && !stalled){Sleep(2750);stalled=true;}
        }
        float rgba[]={0.04f,float((++tick)%120)/600.f,0.28f,1};ctx->ClearRenderTargetView(rt.Get(),rgba);
        if(FAILED(swap->Present(0,0)))return 5;Sleep(16);
    }
    return 0;
}
