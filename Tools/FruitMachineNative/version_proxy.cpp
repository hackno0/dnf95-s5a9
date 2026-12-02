#include <windows.h>
#include "d3d9_hook.h"

namespace {
HMODULE g_realVer = nullptr;

FARPROC g_pGetFileVersionInfoA = nullptr;
FARPROC g_pGetFileVersionInfoByHandle = nullptr;
FARPROC g_pGetFileVersionInfoExA = nullptr;
FARPROC g_pGetFileVersionInfoExW = nullptr;
FARPROC g_pGetFileVersionInfoSizeA = nullptr;
FARPROC g_pGetFileVersionInfoSizeExA = nullptr;
FARPROC g_pGetFileVersionInfoSizeExW = nullptr;
FARPROC g_pGetFileVersionInfoSizeW = nullptr;
FARPROC g_pGetFileVersionInfoW = nullptr;
FARPROC g_pVerFindFileA = nullptr;
FARPROC g_pVerFindFileW = nullptr;
FARPROC g_pVerInstallFileA = nullptr;
FARPROC g_pVerInstallFileW = nullptr;
FARPROC g_pVerLanguageNameA = nullptr;
FARPROC g_pVerLanguageNameW = nullptr;
FARPROC g_pVerQueryValueA = nullptr;
FARPROC g_pVerQueryValueW = nullptr;

void LoadRealVersionDll() {
    if (g_realVer) return;
    wchar_t sysDir[MAX_PATH]{};
    UINT n = GetSystemDirectoryW(sysDir, MAX_PATH - 16);
    if (n == 0) return;
    wcscat(sysDir, L"\\version.dll");
    g_realVer = LoadLibraryW(sysDir);
    if (!g_realVer) return;
    g_pGetFileVersionInfoA = GetProcAddress(g_realVer, "GetFileVersionInfoA");
    g_pGetFileVersionInfoByHandle = GetProcAddress(g_realVer, "GetFileVersionInfoByHandle");
    g_pGetFileVersionInfoExA = GetProcAddress(g_realVer, "GetFileVersionInfoExA");
    g_pGetFileVersionInfoExW = GetProcAddress(g_realVer, "GetFileVersionInfoExW");
    g_pGetFileVersionInfoSizeA = GetProcAddress(g_realVer, "GetFileVersionInfoSizeA");
    g_pGetFileVersionInfoSizeExA = GetProcAddress(g_realVer, "GetFileVersionInfoSizeExA");
    g_pGetFileVersionInfoSizeExW = GetProcAddress(g_realVer, "GetFileVersionInfoSizeExW");
    g_pGetFileVersionInfoSizeW = GetProcAddress(g_realVer, "GetFileVersionInfoSizeW");
    g_pGetFileVersionInfoW = GetProcAddress(g_realVer, "GetFileVersionInfoW");
    g_pVerFindFileA = GetProcAddress(g_realVer, "VerFindFileA");
    g_pVerFindFileW = GetProcAddress(g_realVer, "VerFindFileW");
    g_pVerInstallFileA = GetProcAddress(g_realVer, "VerInstallFileA");
    g_pVerInstallFileW = GetProcAddress(g_realVer, "VerInstallFileW");
    g_pVerLanguageNameA = GetProcAddress(g_realVer, "VerLanguageNameA");
    g_pVerLanguageNameW = GetProcAddress(g_realVer, "VerLanguageNameW");
    g_pVerQueryValueA = GetProcAddress(g_realVer, "VerQueryValueA");
    g_pVerQueryValueW = GetProcAddress(g_realVer, "VerQueryValueW");
}
} // namespace

#define PROXY_STUB(name, ptrVar) \
    extern "C" __attribute__((naked)) void Proxy_##name() { \
        __asm__ __volatile__("jmp *%0" : : "m"(ptrVar)); \
    }

PROXY_STUB(GetFileVersionInfoA, g_pGetFileVersionInfoA)
PROXY_STUB(GetFileVersionInfoByHandle, g_pGetFileVersionInfoByHandle)
PROXY_STUB(GetFileVersionInfoExA, g_pGetFileVersionInfoExA)
PROXY_STUB(GetFileVersionInfoExW, g_pGetFileVersionInfoExW)
PROXY_STUB(GetFileVersionInfoSizeA, g_pGetFileVersionInfoSizeA)
PROXY_STUB(GetFileVersionInfoSizeExA, g_pGetFileVersionInfoSizeExA)
PROXY_STUB(GetFileVersionInfoSizeExW, g_pGetFileVersionInfoSizeExW)
PROXY_STUB(GetFileVersionInfoSizeW, g_pGetFileVersionInfoSizeW)
PROXY_STUB(GetFileVersionInfoW, g_pGetFileVersionInfoW)
PROXY_STUB(VerFindFileA, g_pVerFindFileA)
PROXY_STUB(VerFindFileW, g_pVerFindFileW)
PROXY_STUB(VerInstallFileA, g_pVerInstallFileA)
PROXY_STUB(VerInstallFileW, g_pVerInstallFileW)
PROXY_STUB(VerLanguageNameA, g_pVerLanguageNameA)
PROXY_STUB(VerLanguageNameW, g_pVerLanguageNameW)
PROXY_STUB(VerQueryValueA, g_pVerQueryValueA)
PROXY_STUB(VerQueryValueW, g_pVerQueryValueW)

BOOL WINAPI DllMain(HINSTANCE hinst, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) {
        DisableThreadLibraryCalls(hinst);
        LoadRealVersionDll();
        InstallD3D9IatHookIfArad();
    } else if (reason == DLL_PROCESS_DETACH) {
        UninstallD3D9Hook();
        if (g_realVer) {
            FreeLibrary(g_realVer);
            g_realVer = nullptr;
        }
    }
    return TRUE;
}
