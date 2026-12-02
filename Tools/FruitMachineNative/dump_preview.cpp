#include "fruit_ui.h"
#include <windows.h>
#include <cstdio>

int wmain(int argc, wchar_t** argv) {
    const wchar_t* panelOut = (argc > 1) ? argv[1] : L"native_panel.png";
    const wchar_t* iconOut = (argc > 2) ? argv[2] : L"native_icon.png";
    bool ok = FruitUiDumpPng(panelOut, iconOut);
    printf("FruitUiDumpPng => %s\n", ok ? "OK" : "FAIL");
    return ok ? 0 : 1;
}
