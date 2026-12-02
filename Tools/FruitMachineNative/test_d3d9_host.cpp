#include <windows.h>
#include <d3d9.h>
#include <cstdio>

int main() {
    printf("sizeof(D3DPRESENT_PARAMETERS)=%u sizeof(D3DFORMAT)=%u\n",
           (unsigned)sizeof(D3DPRESENT_PARAMETERS), (unsigned)sizeof(D3DFORMAT));
    HWINSTA ws = GetProcessWindowStation();
    char wsName[128]{};
    GetUserObjectInformationA(ws, UOI_NAME, wsName, sizeof(wsName), nullptr);
    printf("WinStation=%s\n", wsName);

    WNDCLASSW wc{};
    wc.lpfnWndProc = DefWindowProcW;
    wc.hInstance = GetModuleHandleW(nullptr);
    wc.lpszClassName = L"D3D9DiagWnd";
    RegisterClassW(&wc);
    HWND hwnd = CreateWindowExW(0, wc.lpszClassName, L"ARAD", WS_POPUP | WS_VISIBLE,
                                0, 0, 800, 600, nullptr, nullptr, wc.hInstance, nullptr);
    MSG msg;
    while (PeekMessageW(&msg, nullptr, 0, 0, PM_REMOVE)) { TranslateMessage(&msg); DispatchMessageW(&msg); }

    IDirect3D9* d3d = Direct3DCreate9(D3D_SDK_VERSION);
    D3DCAPS9 caps{};
    HRESULT hrCaps = d3d->GetDeviceCaps(0, D3DDEVTYPE_HAL, &caps);
    printf("GetDeviceCaps(HAL)=0x%08lx DevCaps=0x%08lx\n", (unsigned long)hrCaps, (unsigned long)caps.DevCaps);
    HRESULT hrChk = d3d->CheckDeviceType(0, D3DDEVTYPE_HAL, D3DFMT_X8R8G8B8, D3DFMT_X8R8G8B8, TRUE);
    printf("CheckDeviceType(X8R8G8B8)=0x%08lx\n", (unsigned long)hrChk);

    D3DPRESENT_PARAMETERS pp{};
    pp.BackBufferWidth = 800;
    pp.BackBufferHeight = 600;
    pp.BackBufferFormat = D3DFMT_X8R8G8B8;
    pp.BackBufferCount = 1;
    pp.SwapEffect = D3DSWAPEFFECT_DISCARD;
    pp.hDeviceWindow = hwnd;
    pp.Windowed = TRUE;
    pp.PresentationInterval = D3DPRESENT_INTERVAL_IMMEDIATE;

    IDirect3DDevice9* dev = nullptr;
    HRESULT hr = d3d->CreateDevice(0, D3DDEVTYPE_HAL, hwnd, D3DCREATE_HARDWARE_VERTEXPROCESSING | D3DCREATE_MULTITHREADED, &pp, &dev);
    printf("CreateDevice(HAL, HW|MT)=0x%08lx dev=%p\n", (unsigned long)hr, (void*)dev);
    if (FAILED(hr)) {
        hr = d3d->CreateDevice(0, D3DDEVTYPE_HAL, hwnd, D3DCREATE_MIXED_VERTEXPROCESSING, &pp, &dev);
        printf("CreateDevice(HAL, MIXED)=0x%08lx dev=%p\n", (unsigned long)hr, (void*)dev);
    }
    if (SUCCEEDED(hr) && dev) {
        for (int f = 0; f < 3; ++f) {
            dev->Clear(0, nullptr, D3DCLEAR_TARGET, 0xFF102030, 1.0f, 0);
            dev->BeginScene();
            dev->EndScene();
            hr = dev->Present(nullptr, nullptr, nullptr, nullptr);
            printf("Present #%d => 0x%08lx\n", f, (unsigned long)hr);
        }
        // Simulate click on HUD icon & render open Fruit Machine!
        SendMessageW(hwnd, WM_LBUTTONDOWN, MK_LBUTTON, MAKELPARAM(400, 535));
        SendMessageW(hwnd, WM_LBUTTONUP, 0, MAKELPARAM(400, 535));
        for (int f = 0; f < 3; ++f) {
            dev->Clear(0, nullptr, D3DCLEAR_TARGET, 0xFF102030, 1.0f, 0);
            dev->BeginScene();
            dev->EndScene();
            hr = dev->Present(nullptr, nullptr, nullptr, nullptr);
            printf("Open Present #%d => 0x%08lx\n", f, (unsigned long)hr);
        }
        hr = dev->Reset(&pp);
        printf("Reset => 0x%08lx\n", (unsigned long)hr);
        hr = dev->Present(nullptr, nullptr, nullptr, nullptr);
        printf("Post-Reset Present => 0x%08lx\n", (unsigned long)hr);
        dev->Release();
    }
    d3d->Release();
    DestroyWindow(hwnd);
    return dev ? 0 : 4;
}
