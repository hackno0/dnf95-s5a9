# 轮回 90 → 95JP 2.2.7 融合开服与配套运维手册

本项目在 [ServerS5A9](https://gitgud.io/licocon/servers5a9)（95JP 2.2.7，`AGPL-3.0-only`）基础上，完整实现了 **90 源端设定融合 + 服务端规则热更新 + 统一控制中心/GM后台 + 6 路并发独立登录器** 四大组件。

---

## 一、四件套架构总览

| 组件 | 源码目录 | 核心职责 |
|---|---|---|
| **PVF & NPK 融合工具** | `Tools/Pvf90Fusion/` | 精确解析与无损重打包 95JP `protected_nkpi` 加密 PVF（逐字节还原 `"hash"` 索引区），将 90 端经济/活动/商店/徽章/神器调整箱/暖暖外观安全融合至 95JP 2.2.7，并审计与提取零冲突 NPK 补丁。 |
| **95 定制服务端** | `Server/DfoServer/` | 严格遵循 `S5A9001` 架构边界，在原版 95 基础上新增开服安全限流开关与 7 项热重载 90 运营规则（`Data/ops-rules.json`），零侵入保持原版默认行为。 |
| **服务端控制中心 & GM 后台** | `Tools/OpsControlCenter/` | Web 控制台（10 大功能面板）：进程启停与实时日志、SQLite 在线热备、28.5 万全物品搜索与 10.7 万真实 PNG 图标、90 规则一键预设、CDK/全服口令码、邀请码与注册策略、注册 1000 点券新手礼、账号共享特权卡、封禁踢线、每周深渊史诗排行、Range 206 + ETag 客户端热更新分发。 |
| **Windows 玩家登录器** | `Tools/PlayerLauncher/` | 独立深色 WinForms 客户端（`DNF95Launcher.exe`）：注册（含邀请码）/ PBKDF2 密码登录 / 记住账号 / 公告 / 福利中心（CDK、特权每日领、注册礼、深渊榜）/ 95JP 宽屏与模型/插件 INI 自动同步 / 6 路并发增量更新 / 原生 16 段 CLI 直接启动 `ARAD.exe`（自动加载 `95JP.dll`）。 |

---

## 二、90 → 95 PVF & NPK 融合使用说明 (`Tools/Pvf90Fusion`)

支持生成两种融合版 `Script.pvf` 及零冲突 NPK 增量补丁（永不覆盖原文件）：

```powershell
# 1. 冲突审计（PVF 物品/任务/商店/异界徽章 + 全量 NPK IMG 覆盖检查）
dotnet run --project Tools/Pvf90Fusion -c Release -- audit `
  --pvf95 "<95JP2.2.7>/Script.pvf" `
  --pvf90 "<90源端R4>/Script.pvf" `
  --npk95 "<95JP2.2.7>/ImagePacks2" `
  --npk90 "<90客户端>/ImagePacks2" `
  --out "./audit_report"

# 2. 生成核心功能融合版 PVF（推荐首发测试，11 处精准补丁 + 779 条增量追加）
dotnet run --project Tools/Pvf90Fusion -c Release -- build-core `
  --pvf95 "<95JP2.2.7>/Script.pvf" `
  --pvf90 "<90源端R4>/Script.pvf" `
  --out "./build_output/pvf_fused_core/Script.pvf"

# 3. 生成完整暖暖外观融合版 PVF（包含核心设定 + 暖暖/配套/樱花礼盒与全套外观，自动保护 95 原生神器克隆装扮 420960000..420960111）
dotnet run --project Tools/Pvf90Fusion -c Release -- build-full `
  --pvf95 "<95JP2.2.7>/Script.pvf" `
  --pvf90 "<90源端R4>/Script.pvf" `
  --out "./build_output/pvf_fused_full/Script.pvf"

# 4. 打包零冲突 NPK 增量补丁（仅提取 95 端缺失的 165 条 IMG，输出 85 个零冲突 NPK 清单）
dotnet run --project Tools/Pvf90Fusion -c Release -- pack-npk-overlay `
  --npk95 "<95JP2.2.7>/ImagePacks2" `
  --npk90 "<90客户端>/ImagePacks2" `
  --out "./build_output/npk_overlay"
```

### 已融合的 90 核心设定清单
- **R3 在线与全勤奖励**（`etc/pcroomtimepoint.etc`，完整保留 95 `[exit alarm]` 段）
- **史诗制作进度加速 `7 → 50`**（`etc/epicproduction/epicproduction.etc`）
- **公会勋章/守护珠合成概率提升**（`etc/guilddungeoncompound.etc`）
- **公会副本 20 倍公会贡献证书**（`etc/guild/guilddungeon/0_2way6dungeon.etc`，完整保留 95 `[dungeon reset info]` 段）
- **赛丽亚商店追加 90 `副职业` & `晶块` 分页**（不覆盖 95 原有团本商店分页）
- **阿尔伯特 3000 万/5000 万金币偷学任务**（完整保留 95 `[exception filter]`）
- **艾肯装备材料兑换 `10 → 15`**
- **305 种异界徽章 + 305 个 `.apd`（`90000..90304`）+ 自选礼盒 `840264999`**
- **6 档代币券兑换券 `840266001–840266006`**（对接 95 原生代币券 `2681762`，与真点券严格分离）
- **装扮徽章随机单提取器 `10009990`**（原子提取 1 枚已镶嵌徽章，保留孔位类型与其余徽章）
- **装扮属性调整箱（神器）`10010001`**（移除旧 90 装扮白名单限制，自动兼容全部 95+90 神器天空与神器克隆）
- **新手礼盒 `840265000..14`、18 种赛丽亚晶块/附魔补给包 `490912001..18`、30 天黑钻 `900000030`、稀有克隆武器 `201609190..204`**

---

## 三、服务端 90 运营规则热更新 (`Data/ops-rules.json`)

无此文件时服务端保持 100% 原版 95 规则；在控制中心 **「90融合规则」** 面板点击 **「一键填入 90「轮回」实配预设」** 即可实时生效（无需重启）：
1. **疲劳上限**：普通 `188` / 黑钻 `328`
2. **附魔师经验扣费**：`28,117` 金币 / 每实际 `+1` 点经验（至 `1195` 满级，余额不足原子回滚）
3. **禁止玩家自行退会开关**：可随时开关（防恶意退会）
4. **深渊掉落倍率**：装备掉落数量倍率 `150%`
5. **史诗出货点券返利 + 每周深渊榜**：拾取 Lv75–95 史诗自动按阶梯直充 `50–80` **真点券**，并记录至 `Data/abyss-events.jsonl` 驱动每周深渊排行榜
6. **团本二阶段加赠代币券礼盒 `840266003`（1000 代币券）**：安徒恩 3/4/5 张（85/10/5%）、卢克与超时空漩涡 8/9/10 张（90/7/3%）、普雷 10/12/15 张（90/7/3%），幂等防重邮件发放
7. **装扮徽章提取器 `10009990`**：服务端原生原子实现
8. **全服 GM 广播**：`POST /api/broadcast`（`NOTI 0x06AD`）与玩家账号 PBKDF2 校验接口 `POST /api/accounts/verify`

---

## 四、部署与开服指南（Windows / Linux）

### 1. 一键编译全部发布产物
```powershell
.\Tools\Deploy\build-release.ps1
```
产物输出至 `dist/release/`（包含 `DfoServer`、`Pvf90Fusion`、`OpsControlCenter`、`PlayerLauncher`）。

### 2. 配置并启动服务端控制中心
1. 复制 `Tools/OpsControlCenter/ops-control.example.json` 为 `ops-control.json`，填好：
   - `dfoServerExecutable`、`pvfPath`（指向融合版 `Script.pvf`）、`gameDataDir`
   - `publicGameIp`（服务器公网 IP）
   - `catalogDbPath`、`iconIndexPath`、`iconsPackPath`（指向 95JP 2.2.7 `app-runtime` 目录，启用 28.5 万物品秒搜与 10.7 万真实 PNG 图标）
   - `clientUpdateDir`（放入需分发给玩家的融合版 `Script.pvf` 与 `ImagePacks2/*.NPK` 补丁，自动扫描生成 SHA256 清单）
2. 运行：
   ```powershell
   .\OpsControlCenter.exe --config .\ops-control.json
   ```
3. 浏览器打开 `http://<服务器IP>:28080` 登录后台：
   - **首次默认管理员账号**：`admin` / `Admin@95S5A9`（**请首次登录后立即在右上角修改密码！**）
   - 在 **「服务端总览」** 点击启动 `DfoServer`（已自动启用 `--allow-free-recharge Off --auto-register Off` 生产安全参数）。

### 3. 防火墙与安全端口规划
| 端口 | 协议 | 用途 | 外网策略 |
|---|---|---|---|
| `23100` | TCP | 频道登录服 | **对外开放** |
| `23101` | TCP | 游戏主服 | **对外开放** |
| `23104` | TCP | `DisplayCompat` 宽屏/几何同步（已禁用免费充值） | **对外开放** |
| `23105–23148` | TCP | 频道入口连接段 | **对外开放** |
| `28080` | TCP | 服务端控制中心 & 玩家登录器网关（可前置 Nginx HTTPS） | **对外开放** |
| `23102` | TCP | 内部 GM Socket | **严禁对外开放（仅 `127.0.0.1`）** |
| `23103` | TCP | 内部 GM Web API | **严禁对外开放（仅 `127.0.0.1`）** |

### 4. 分发玩家登录器 (`DNF95Launcher.exe`)
将 `dist/release/PlayerLauncher/` 目录文件打包发给玩家（需客户端安装 `.NET 10 Desktop Runtime` 或发布为自包含单文件），默认在 `launcher.json` 中预置 `controlCenterUrl` 指向 `http://<服务器IP>:28080` 即可：
- 玩家首次打开选择 95JP 2.2.7 客户端目录，点击 **「6路检查更新」** 自动高速增量同步融合版 `Script.pvf` 与补丁 NPK；
- 支持界面切换 **4:3 原生 / 16:9 真宽屏**、**男鬼剑 / 女格斗原版与新模型**、**多开 / 连发 / 内置助手**，点击 **「启动游戏」** 自动写好 `client.ini` + `DisplayCompat.ini` 并直接拉起 `ARAD.exe`。
