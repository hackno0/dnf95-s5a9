# 定制开服与迁移改造更新日志

本仓库基于上游 [ServerS5A9](https://gitgud.io/licocon/servers5a9)（`master` 分支提交 `cb12fd693fadf69c0127f746cf53d73ca3e7356d`，对应 95JP 2.2.7），遵循 `AGPL-3.0-only` 许可，保留全部原始版权、许可与第三方声明。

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

### 3. 后续计划（阶段 2–5）
- **阶段 2**：90 源端 → 95JP 2.2.7 离线数据迁移工具（含 395 种未命中物品映射表与干跑核对）。
- **阶段 3**：统一服务端控制平台 + 带图标 Web GM 后台 + `bcrypt` 老号无缝登录迁移网关 + 新号注册/CDK。
- **阶段 4**：Windows 玩家端独立登录器（对接控台、自动配置联机地址与宽屏/插件选项）。
- **阶段 5**：Windows / Linux x64 生产部署包与运维脚本整理。
