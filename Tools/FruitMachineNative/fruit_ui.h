#pragma once
#include <windows.h>
#include <d3d9.h>

void FruitUiInit();
void FruitUiShutdown();
void FruitUiOnLostDevice();

// 每帧在 D3D9 Present 之前调用：在 backbuffer 上绘制活动栏小图标（以及开启时的完整水果机面板）
void FruitUiRender(IDirect3DDevice9* device, int backbufW, int backbufH);

// 挂接在 ARAD.exe 的 WndProc：返回 true 表示该输入已被水果机消耗（不穿透到游戏）
bool FruitUiHandleWndProc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam);

// 离线渲染测试钩子：把当前渲染的水果机 ARGB 画布保存为 PNG（用于验收）
bool FruitUiDumpPng(const wchar_t* panelPngPath, const wchar_t* iconPngPath);
