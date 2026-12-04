#pragma once
#include <windows.h>
#include <d3d9.h>

struct FruitSharedState;

void FruitUiInit();
void FruitUiShutdown();
void FruitUiOnLostDevice();

// 由 ARAD.exe 1186 号原生 HUD 按钮点击触发开关
void FruitUiToggle();
void FruitUiCloseIfOpen();
bool FruitUiIsPanelOpen();
bool FruitUiIsEnabled();
FruitSharedState* FruitUiGetSharedState();

// 仅当水果机主面板开启时在 EndScene 内渲染主面板（不再绘制外部悬浮樱桃图标）
void FruitUiRender(IDirect3DDevice9* device, int backbufW, int backbufH);

// 挂接在 ARAD.exe 的 WndProc：仅当水果机面板开启时处理并拦截面板输入
bool FruitUiHandleWndProc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam);

// 离线渲染测试钩子：把当前渲染的水果机 ARGB 画布保存为 PNG（用于验收）
bool FruitUiDumpPng(const wchar_t* panelPngPath, const wchar_t* unusedIconPath = nullptr);
