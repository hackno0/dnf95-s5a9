#pragma once
#include <windows.h>

// 对当前宿主进程（仅 ARAD.exe）安装 d3d9.dll!Direct3DCreate9 IAT Hook
void InstallD3D9IatHookIfArad();
void UninstallD3D9Hook();
