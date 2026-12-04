# 定制开服与迁移改造更新日志

本仓库基于上游 [ServerS5A9](https://gitgud.io/licocon/servers5a9)（`master` 分支提交 `cb12fd693fadf69c0127f746cf53d73ca3e7356d`，对应 95JP 2.2.7），遵循 `AGPL-3.0-only` 许可，保留全部原始版权、许可与第三方声明。

## 2026-12-04（阶段 2 & 3：客户端显示补丁工具 + 开服安全、并发防刷与进程容灾加固）

- **客户端显示修复补丁工具（`Tools/ClientPatches/20261203-display/` & `Docs/模块/`）**：
  - 引入经 SHA256 严格校验的 `apply_client_delta.py`（频道标题 TLS 次序修复、`RuntimeLayout` 及团队安徒恩 4 卡兼容桥）与 `apply_exact_npk_delta.py`，默认内存校验、拒绝无备份覆盖。
- **服务端安全收口（`Server/DfoServer/Infrastructure/ServerRuntime.cs`）**：
  - 仅在 `AllowAutoRegister` 为 `On` 时自动初始化默认测试账号 `10000`；正式服传 `--auto-register Off` 时清库重建不再回种默认测试账号。
- **运维控制中心安全、防并发刷取与自动容灾（`Tools/OpsControlCenter/`）**：
  - **修复自动热备份死循环重置 Bug**（`SqliteBackupService.cs`）：修复原 `ExecuteAsync` 每 5 分钟将 `nextAutoBackupUtc` 重新延后 60 分钟导致整点自动备份永不触发的缺陷，并加锁保护调度状态。
  - **修复新手注册礼并发双领漏洞与邀请码空耗**（`OpsDatabase.cs`、`Program.cs`）：新增事务级 `pending -> claiming -> granted/pending` 预占状态机及启动异常态恢复；注册底层失败时自动退回已扣减的邀请码次数。
  - **防 `X-Forwarded-For` 伪造与公开接口防爆破限流**（`Program.cs`、`PublicRateLimiter.cs`）：仅本机回环反代才采信 `X-Forwarded-For`；为 `/api/public/login`（IP/账号 5 分钟内错误 12 次返回 429）和 `/api/public/register`（同 IP 10 分钟限 10 次返回 429）增加滑动窗口限流。
  - **游戏服开机自启与崩溃看门狗**（`OpsConfig.cs`、`ServerProcessManager.cs`、`DfoServerWatchdogService.cs`）：新增 `AutoStartDfoServer` 与 `AutoRestartOnCrash`（带主动停服标记隔离与 10 分钟 5 次熔断保护）。
  - **水果机高倍溢出与断连漏发修复**（`FruitMachineService.cs`）：总返分全程改用 `long` 计算防极端溢出；中奖发奖阶段脱离 HTTP 取消令牌并支持最多 3 次短暂异常自动重试。

## 2026-12-04（多人联机稳定性移植与基线自测修复）

- **组队与决斗场 64 路 UDP 联机中继（`Network/Relay/`）**：
  - 按 `S5A9001` 分层约束移植 `PartyRelayGroup` 与 `PartyRelayService`（默认开启，UDP 端口池 `23200–23263`，按队伍/决斗房间复用端口，成员全部离开即释放；同公网 IP 静默换源 60 秒自动重绑，非成员来源数据报直接丢弃）。
  - 自动沿用 `--server-ip` 公网地址，新增 `--party-relay`、`--party-relay-base-port`、`--party-relay-pool`、`--party-relay-rebind-timeout` 与 `--public-address` 参数与端口冲突校验。
  - 通过回调注入接通 `PartyService` / `PvpArenaService` 离队归还、`CharacterHandler` / `PlayerInteractionHandler` 来源学习、以及 `DungeonHandler.Party` / `PartyProjection` / `PvpArenaProjection` 的 `USER_UDP_IP_PORT` 重写，并移植通过 `PartyRelayTests`。
- **超时空漩涡 `1525` 黑/白世界入场占位显示（`Game/Raids/` & `Network/Projection/`）**：
  - 移植 `AntonRaidBattle.FiendwarWorldDisplay.cs`（`CaptureFiendwarWorldOccupants`）与 `FiendwarWorldOccupants` 状态字段，在 `FIEND_WAR_BOARD_USER_INFO`（`1525`）投影中准确反映 `30/31` 黑白世界占位，并同步移植 `FiendwarBattlefieldTests.WorldDisplay` 与 `FiendwarRecoveryTests.WorldDisplay`。
- **修复基线 `--selftest-core` 遗留断言失败**：
  - 清理 `Game/Events/ServerEventDefinition.cs` 中已退役活动 `PumpkinballAmplifierPolicy.EventId`（匹配 `ServerEventTests` 与 `ServerDefaultsUpgradeTests`）。
  - 修正 `SelfTests/Inventory/AvatarPresetTests.cs:345` 误传 `bagC` 为不存在槽位导致的预置失败，对齐测试资产 `bagB`（UID `13`）。
  - 修复 `Infrastructure/ServerRuntime.cs` 中缺失 `pc-room.json` 时的默认网吧身份判定（`false -> true`），与注释及 `BlackDiamondTests` 保持一致。

## 2026-12-01（阶段 1：基线可编译修复 + 开服安全与限流开关）

### 1. 上游 `cb12fd69` 同步基线修复
- 清理 `Persistence/AuthenticationRepository.cs` 中重复合入的旧版 `TryUpdate`（保留含 `retired_accounts` 守卫的 v219 版本）。
- 清理 `Network/Projection/TownProjection.cs` 中两处重复定义的方法（`RefreshRaidScope` 与 `PublishExitEnterCountsAsync`）。
- 补齐 2.2.7 同步遗漏的 `SupportCompanionResources.AccountTemplate(int)` 5 职业中性载体编号映射（`36950–36954`）、`DungeonSupportScene` 记录及 `GameProtocolHandler` 4 个可选参数，恢复 `.NET 10 SDK` 全量 0 警告 0 错误构建。

### 2. 新增开服安全与运维可控参数（默认兼容原版开发与自测）
- `--allow-free-recharge <On|Off>`（默认 `On`）：设为 `Off` 时关闭 `23104` 端口内置免费模拟充值页面与 API（返回 HTTP `403`），**完整保留**同端口的 `DisplayCompat` 宽屏/原生共同地图几何校验接口与静态页。
- `--auto-register <On|Off>`（默认 `On`）：设为 `Off` 时在 PBKDF2 派生前直接拒绝陌生账号登录，禁止登录自动建号（改由 GM 接口 `/api/accounts/register` 或外部控台/登录器注册）。
- `--max-game-connections <16..2048>`（默认 `128`）：支持按服务器规格调整游戏连接与 Native 连接并发池上限（频道连接池按 `max(64, n/2)` 联动）。
- `--min-clear-ms <0..600000>`（默认 `0` 关闭）+ `--fast-clear-action <Audit|Reject>`（默认 `Audit`）：在正式副本结算提交前校验通关耗时（自动豁免练习模式、新角色教学、修炼场 `5000` 与职业体验 `7142`）；低于阈值时记录 `WARN` 事件 `dungeon_fast_clear_anomaly` / `dungeon_fast_clear_rejected`，`Reject` 模式下拒发本次结算。

### 3. 阶段 2（2026-12-01 完成）：90 → 95 PVF/NPK 融合 + 90 运营规则 + 服务端控制中心与 GM 后台 + 独立登录器
- **PVF & NPK 无损融合工具（`Tools/Pvf90Fusion/`）**：
  - 完整逆向并逐字节验证 95JP `protected_nkpi`（`0x69706B6E`）归档写入与 `"hash"` 索引区重构算法（与 95JP 2.2.7 `16,479,328 B` 及 90 R4 `12,775,708 B` 逐字节一致）。
  - 完成 90 源端 PVF 全部改造点与 96 个定制 NPK 对 95JP 2.2.7（7,805 个 NPK / 330,547 条 IMG）的全量冲突审计。
  - 实现 `build-core`（核心玩法融合，11 处精准替换 + 779 条追加）、`build-full`（含暖暖/配套/樱花外观，25 处替换 + 90,160 条追加，跳过 `420960000..420960111` 保护 95 原生神器克隆）及 `pack-npk-overlay`（零冲突 85 个 NPK 清单 + 165 条缺失 IMG 增量 NPK 包）。两版融合 PVF 均已通过 `DfoServer` 实机满载启动与物品解析验证。
- **服务端 90 运营规则热更新（`Server/DfoServer/`）**：
  - 遵循 `S5A9001` 分层约束新增 `Game/Settings/OpsRulesSettings.cs` 与 `Infrastructure/OpsRulesConfiguration.cs`（`Data/ops-rules.json` 乐观锁热重载）。
  - 实装 7 项 90 核心机制：普通/黑钻可配疲劳上限（188/328）、装扮徽章随机单提取器（`10009990`）、附魔师 `28,117` 金币/经验扣费与原子回滚、禁止自行退会开关、深渊装备掉落数量倍率（150%）+ 史诗阶梯点券返利与 `abyss-events.jsonl` 榜源、团本二阶段权重加赠 `840266003` 代币券礼盒邮件、以及 GM 全服广播（`POST /api/broadcast`）与账号 PBKDF2 校验（`POST /api/accounts/verify`）。
- **统一服务端控制中心 & Web GM 后台（`Tools/OpsControlCenter/`）**：
  - 完整复刻并超越 90 端管理平台：管理员 PBKDF2-SHA256 登录与防爆破锁定、`DfoServer` 进程启动/优雅停服（`stop.request`）/重启与实时日志、SQLite Online Backup API 定时与手动热备、28.5 万全物品秒搜 + 10.7 万真实 PNG 图标渲染、90 规则一键预设面板、95 原生掉落/AI/支援兵配置、批次 CDK 与全服口令码（防重发放）、邀请码与注册策略（开放/邀请/关闭、IP 限额、1000 点券新手礼）、账号共享特权卡每日福利、账号/IP 封禁踢线、每周深渊史诗排行、HTTP Range 206 + Strong ETag 客户端更新分发与全操作审计日志。
- **Windows 独立玩家登录器（`Tools/PlayerLauncher/`）**：
  - 复用 90 端 6 路并发下载器 `ParallelFileDownloader.cs` 实现高速 SHA256 增量更新；对接管理中心 PBKDF2 玩家鉴权与 `X-Player-Token` 福利防伪；内置 95JP 宽屏/原生档案、男鬼剑/女格斗模型与 4 大内置插件 INI 自动同步；按实证反汇编的 16 段 `?` CLI 参数直启 `ARAD.exe`（原生 PE 导入 `95JP.dll`）。
- **部署手册与脚本**：新增 [README_FUSION.md](README_FUSION.md)、`Tools/OpsControlCenter/ops-control.example.json`、`Tools/Deploy/build-release.ps1`、`Tools/Deploy/start-ops-control.ps1`。

### 4. 下一步（阶段 3，按用户确认优先级排期）
- **90 源端 MySQL `dump.sql` → 95JP SQLite `game.db` 玩家数据离线迁移工具**（含 395 种未命中物品映射表、`bcrypt` 老号密码兼容与干跑对账）。
