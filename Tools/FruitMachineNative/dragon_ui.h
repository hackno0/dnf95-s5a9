#pragma once
#include <windows.h>
#include <d3d9.h>

void DragonUiInit();
void DragonUiShutdown();
void DragonUiOnLostDevice();

// 每 ~250ms 在主渲染线程驱动：仅在城镇内轮询龙袍按钮状态并管理可见性
void DragonUiTick(bool inTown);

// 返回当前帧是否需要绘制龙袍交互按钮
bool DragonUiShouldRender();

// 在 EndScene 现有固定管线状态内绘制两个 28x28 龙袍按钮（红框位置）
void DragonUiRender(IDirect3DDevice9* device, int backbufW, int backbufH);

// 拦截按钮点击并异步触发 /api/public/dragon-action
bool DragonUiHandleWndProc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam);

// 离线渲染测试钩子：输出待机（2字）与激活（2x2四字）4x PNG 预览图用于视觉比对
bool DragonUiDumpPreviewPng(const wchar_t* idlePngPath, const wchar_t* activePngPath);
