#include "fruit_ui.h"
#include "dragon_ui.h"
#include <windows.h>
#include <cstdio>

int main(int argc, char** argv) {
    bool ok = DragonUiDumpPreviewPng(L"dragon_idle_4x.png", L"dragon_active_4x.png");
    bool ok2 = FruitUiDumpPng(L"native_panel.png");
    printf("DragonUiDumpPreviewPng => %s | FruitUiDumpPng => %s\n", ok ? "OK" : "FAIL", ok2 ? "OK" : "FAIL");
    return (ok && ok2) ? 0 : 1;
}
