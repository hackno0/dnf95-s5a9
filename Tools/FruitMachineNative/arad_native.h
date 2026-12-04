#pragma once
#include <windows.h>

// 初始化 ARAD.exe 原生函数校验与 1186 号活动栏按钮点击 Hook（非 ARAD.exe 进程自动跳过）
void AradNativeInit();
void AradNativeShutdown();

// 返回当前是否处于城镇场景（GetCurrentScene() == 1）；若未就绪或非城镇则安全返回 false
bool AradIsInTown();

// 同步原生活动栏中 1186 号按钮（幸运水果机）的显隐状态（仅边沿触发 SetButton）
void AradSyncFruitHudButton(bool wantShow);
