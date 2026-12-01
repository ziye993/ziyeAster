# 真·GPU 绑定：调研结论与模块设计

> 硬件前提：**单 GPU、双物理输出**。  
> 对应需求：`docs/需求文档.md` §5.5；配置模式：`SeatDisplayMode.GpuDirect`（面板「GPU 直输」）。  
> RDP 路径保留为 fallback，见 `ZiyeAster.DisplayHost` / `SeatDisplayMode.Rdp`。  
> 实现进度：阶段1/2 已开工（见 §9）；阶段3 Present 路径未做。

---

## 1. 调研结论

### 1.1 Windows 事实

| 事实 | 含义 |
|------|------|
| 客户端 Windows 上，**物理显示器默认归属控制台会话** | Fast User Switching 断开会话不会把桌面自然画到副屏 |
| WDDM **VidPN**：`Source`（视图 / 主表面链）↔ `Target`（物理输出） | 扩展桌面 = 多 Source 各绑一 Target，但仍在**同一控制台会话的 DWM** 下 |
| 公开用户态 API（CCD / `SetDisplayConfig` / `EnumDisplayDevices`） | 只能改当前控制台拓扑，**不能**做到「Session A 独占 Target0、Session B 独占 Target1」 |
| ASTER 类产品 | 多交互会话 + **内核侧把物理 Target 绑到工作站/会话**；单卡可多座（通常每座 1 屏）；启用常需重启 → 存在显示栈组件 |

### 1.2 路径对照（对本项目）

| 路径 | 结论 |
|------|------|
| 仅用户态改扩展桌面 | **不可达**真·GPU 绑定 |
| 本机 RDP 全屏钉副屏 | **可达**需求观感，非 GPU 直输（已实现，保留） |
| 真绑定 | **必须**有显示相关内核组件（过滤 / 钩子 / 自有 present 策略），深入 `dxgkrnl` / win32k 会话显示所有权；微软**无**公开「会话 ↔ Target」DDI 可直接调用 |

### 1.3 单 GPU 双输出约束

- 两路 Target 共享同一 adapter 的 CRTC / 显存带宽；座位间争用 GPU（3D / 视频）是常态。
- **性能预期**：办公 / 浏览可接受；双座同时高负载游戏不保证流畅，不作为 MVP 目标。
- MVP：**每座位 1 屏**（与需求 §5.5 一致）。一座多屏留到双卡阶段，本文不展开。

### 1.4 明确非目标（本文与后续原型均不做）

- 虚拟机 + GPU 直通充当「多坐席」
- IddCx 虚拟显示器冒充副席
- 镜像驱动（mirror）冒充「直输」
- 静默把 GpuDirect 失败自动切成 RDP（除非配置显式允许，见 §4.2）

---

## 2. 目标架构

### 2.1 总览

```mermaid
flowchart TB
  panel[ZiyeAster.Panel]
  svc[ZiyeAster.Service]
  orch[MultiseatOrchestrator]
  dispIface[ISeatDisplayBackend]
  rdp[RdpDisplayBackend]
  gpu[GpuDirectDisplayBackend]
  hid[ZiyeAsterHidFilter]
  agent[SeatAgent]
  bind[ZiyeAsterDisplayBind_future]
  panel --> svc --> orch
  orch --> hid
  orch --> agent
  orch --> dispIface
  dispIface --> rdp
  dispIface --> gpu
  rdp --> displayHost[DisplayHost_mstsc]
  gpu --> bind
  bind -->|"Target0_Seat1"| mon1[DISPLAY1]
  bind -->|"Target1_Seat2"| mon2[DISPLAY2]
```

### 2.2 与现网分层的关系

| 层 | 现有 | GpuDirect 增量 |
|----|------|----------------|
| UI | Panel 模式下拉已有 | 就绪前文案保持「待实现」 |
| 编排 | `MultiseatOrchestrator` 按 `DisplayMode` 分支 | 抽出 `ISeatDisplayBackend` |
| 输入 | `ZiyeAsterHidFilter` + `SeatAgent` | **不变**（输入与显示解耦） |
| 显示 RDP | `DisplayHost` + mstsc | 封装为 `RdpDisplayBackend` |
| 显示 GPU | 当前仅日志占位 | 未来 `GpuDirectDisplayBackend` + `ZiyeAsterDisplayBind` |

### 2.3 启用语义（GpuDirect）

1. 座位 2 会话已存在（推荐：切换用户登录 `zwd` 再切回；不强依赖 RDP 自动登录）。
2. 键鼠策略照旧：HID filter 截获座位 2 → 服务 → SeatAgent `SendInput`。
3. 显示：`GpuDirectDisplayBackend.Start(...)` → DisplayBind 将副屏 Target 从控制台拓扑拆出，交给座位 2 会话的 desktop / DWM；主屏 Target 留在座位 1（控制台）。
4. 停用：`CLEAR_BINDING` → 恢复单控制台扩展桌面 → 停 HID / Agent → 按现策略处理座位 2 会话（默认注销）。

### 2.4 失败语义（写死）

与当前 RDP 失败策略同类：

- **键鼠隔离可继续启用**；
- 状态消息明确提示「显示未绑定 / DisplayBind 失败」；
- **默认不**自动回退 RDP（见 `GpuDirect.AllowFallbackToRdp`，默认 `false`）。

---

## 3. 模块设计

> 阶段1/2 已落到代码；阶段3 Present 挂钩仍属实验区。

### 3.1 `ISeatDisplayBackend`（用户态）

从 `MultiseatOrchestrator` 按 `DisplayMode` 抽出（`src/service/.../Display/`）。

```csharp
interface ISeatDisplayBackend
{
    SeatDisplayMode Mode { get; }
    (bool Ok, string Message) Start(AppConfig config, int seat2SessionId, string? seat2Password);
    void Stop();
    string GetHealth();
}
```

| 实现 | 职责 | 状态 |
|------|------|------|
| `RdpDisplayBackend` | 启动 / 停止 DisplayHost | 已封装现网 RDP |
| `GpuDirectDisplayBackend` | 打开 `\\.\ZiyeAsterDisplayBind`，下发 `SET_BINDING` / `CLEAR_BINDING` | 阶段2：控制面；Present 待阶段3 |

### 3.2 `ZiyeAsterDisplayBind`（内核）

- **独立驱动项目**（`src/driver/ZiyeAsterDisplayBind`），与 `ZiyeAsterHidFilter` 分离。
- 阶段2：软件控制设备 `\\.\ZiyeAsterDisplayBind`，实现 GET_VERSION / GET_TARGETS / SET_BINDING / CLEAR_BINDING；**不声明** `CAP_PRESENT_PATH`。
- 阶段3：才做 present / 会话可见性挂钩（实验区）。
- 仅本机自用实验；依赖未公开行为则随 Windows 更新易碎。

### 3.3 Panel

- 已有「GPU 直输 / RDP」下拉与密码区显隐。
- GpuDirect 驱动未就绪前：启用时状态应继续表明「仅键鼠隔离，显示通路待实现」。

### 3.4 模块依赖方向

```
Panel → Service → ISeatDisplayBackend
                      ├─ RdpDisplayBackend → DisplayHost
                      └─ GpuDirectDisplayBackend → ZiyeAsterDisplayBind (IOCTL)
Service → ZiyeAsterHidFilter (独立)
Service → SeatAgent (独立)
```

---

## 4. 配置约定

路径仍为 `%ProgramData%\ZiyeAster\config.json`。

### 4.1 已有字段

| 字段 | 说明 |
|------|------|
| `DisplayMode` | `0` = GpuDirect（默认），`1` = Rdp |
| `Seat1.DisplayDeviceName` / `Seat2.DisplayDeviceName` | GDI 名，如 `\\.\DISPLAY1` |

### 4.2 `gpuDirect` 字段

```json
{
  "displayMode": 0,
  "gpuDirect": {
    "allowFallbackToRdp": false,
    "targetMap": [
      { "seatId": 1, "displayDeviceName": "\\\\.\\DISPLAY1", "edidHash": "" },
      { "seatId": 2, "displayDeviceName": "\\\\.\\DISPLAY2", "edidHash": "" }
    ]
  }
}
```

| 字段 | 默认 | 说明 |
|------|------|------|
| `allowFallbackToRdp` | `false` | 为 `true` 时，DisplayBind 失败可改走 RDP |
| `targetMap` | 可空（由座位显示器推导） | GDI `DISPLAY#` → 稳定 Target / EDID 标识 |

---

## 5. DisplayBind 控制面（IOCTL 草案）

控制设备建议名：`\\.\ZiyeAsterDisplayBind`（与 `\\.\ZiyeAsterControl` 分离）。

| 码 | 方向 | 说明 |
|----|------|------|
| `GET_VERSION` | out | 驱动版本 / 能力位 |
| `GET_TARGETS` | out | 枚举本机 adapter 上 Target：Id、是否连接、当前绑定座位、对应 GDI/EDID 提示 |
| `SET_BINDING` | in | `Enabled` + Seat1Target + Seat2Target + Seat2SessionId（及可选 Seat1SessionId） |
| `CLEAR_BINDING` | in | 解除绑定，恢复单控制台扩展桌面拓扑 |

### 5.1 `SET_BINDING` 语义（草案）

- `Enabled=true`：按 Target 映射拆分会话可见性；座位 1 保留主 Target，座位 2 获得副 Target。
- `Enabled=false`：等同 `CLEAR_BINDING`。
- Seat2SessionId 必须为已登录的交互会话；无效则返回明确错误，不半绑定。

### 5.2 安全

- 仅 **LocalSystem**（ZiyeAster 服务）可打开控制设备（ACL 同 HID control 思路）。
- 面板不直连 DisplayBind。

---

## 6. 启用 / 停用时序

### 6.1 启用（GpuDirect）

```mermaid
sequenceDiagram
  participant Panel
  participant Service
  participant Hid as HidFilter
  participant Agent as SeatAgent
  participant Gpu as DisplayBind
  Panel->>Service: Enable DisplayMode=GpuDirect
  Service->>Service: Attach or find Seat2 session
  Service->>Agent: Start in Seat2 session
  Service->>Hid: SET_POLICY Enabled
  Service->>Gpu: SET_BINDING Seat2Session TargetMap
  alt binding OK
    Gpu-->>Service: Ok
    Service-->>Panel: 键鼠隔离 + GPU绑定成功
  else binding fail
    Gpu-->>Service: Error
    Service-->>Panel: 键鼠已启用但显示未绑定
  end
```

### 6.2 停用

1. `CLEAR_BINDING`（若曾绑定）
2. HID `Enabled=false` / 清策略
3. 停止 SeatAgent
4. 按策略注销座位 2 会话
5. 确认 Windows 显示设置恢复为座位 1 控制台下的扩展桌面

### 6.3 与 RDP 模式对照

| 步骤 | Rdp | GpuDirect |
|------|-----|-----------|
| 座位 2 会话 | 需要 | 需要 |
| SeatAgent | 需要 | 需要 |
| HID 策略 | 需要 | 需要 |
| DisplayHost / mstsc | **需要** | **禁止启动** |
| DisplayBind | 不使用 | **需要** |

---

## 7. 风险与救援

### 7.1 风险

| 风险 | 说明 |
|------|------|
| BSOD / 黑屏 / 无法进桌面 | 显示栈错误比 HID 更易导致无法操作 |
| 与 NVIDIA / AMD 控制面板冲突 | 厂商工具改拓扑可能覆盖绑定 |
| 测试签名 / 内存完整性 | 与 HID 相同，加载失败则绑定不生效；加载错误则可能更糟 |
| Windows 更新 | 依赖未公开行为时可能突然失效 |

### 7.2 救援原则

沿用 `docs/安全说明-键鼠风险.md` 的思路，**DisplayBind 单独救援清单**（原型阶段落地脚本）：

1. 开机进 **安全模式**（或已知救援 U 盘 / 恢复环境）。
2. 停止并删除 DisplayBind 服务；从显示相关 filter 链移除服务名（若曾注册）。
3. 删除 `%SystemRoot%\System32\drivers\ZiyeAsterDisplayBind.sys`（名称以原型为准）。
4. 重启；确认扩展桌面恢复后再动 HID。

> 显示组件故障时键鼠可能仍可用（与 HID 变砖相反）；若两者同时安装，救援顺序建议：**先卸显示绑定，再视情况卸 HID**。

### 7.3 使用边界

- **仅本机自用实验**；不做商业分发假设。
- 蓝屏不可接受为常态（需求 §6）；原型须可重复启用/停用且有一键救援。

---

## 8. 后续原型验收标准（非本文实现）

满足以下即视为 GpuDirect 原型成功：

1. 启用后：**无 mstsc / DisplayHost** 进程参与副屏画面。
2. 座位 2 会话 UI 出现在配置的副屏物理输出（如 MSI `DISPLAY2`）。
3. 座位 1 仅占主屏；主屏上不再出现座位 2 桌面（除非用户主动切会话）。
4. 座位 2 键鼠仍只进座位 2（现有 HID 通路）。
5. 停用后：恢复单控制台扩展桌面；可再次启用。

未达标前，面板默认 GpuDirect 仅表示「模式已选、显示通路未实现」；需要副屏桌面时改用 **RDP 模式**。

---

## 9. 本文阶段交付清单

| 项 | 状态 |
|----|------|
| 本调研与模块设计文档 | 本文 |
| `docs/详细设计.md` 交叉引用 | 已同步 |
| 用户态 `ISeatDisplayBackend` + Rdp/GpuDirect | **已开工（阶段1）** |
| DisplayBind 协议 / 客户端 / 控制面驱动骨架 | **已开工（阶段2）** |
| Present 路径（真会话↔Target 绑定） | **未做（阶段3）** |

### 9.1 实操验证顺序（本机）

**阶段1（无需 DisplayBind）**

1. `dotnet build ZiyeAster.sln -c Debug`
2. `.\scripts\Update-Service.ps1`（或既有安装流程）
3. 面板选 **RDP** → 启用：副屏行为与改前一致
4. 面板选 **GPU 直输**（未装 DisplayBind）→ 启用：键鼠隔离成功，状态含「显示未绑定 / 打不开 DisplayBind」

**阶段2（控制面）**

1. `cmd /c "call `"D:\APP\VS\Prod\Common7\Tools\VsDevCmd.bat`" -arch=amd64 && scripts\Build-DisplayBind-Manual.cmd"`
2. 管理员：`.\scripts\Install-DisplayBind.ps1`
3. 管理员：`.\scripts\Verify-DisplayBind.ps1` → 期望 `PresentActive=0` 且 PASS
4. 更新服务后面板 GPU 直输启用 → 消息变为「控制面已就绪，Present 绑定尚未实现」
5. 出问题：`.\scripts\Emergency-Uninstall-DisplayBind.ps1`（不动 HID）

**阶段3（真绑定）** — 未开始；验收标准见 §8。
